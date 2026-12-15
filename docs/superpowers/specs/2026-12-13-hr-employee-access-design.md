# Dar acceso a un empleado desde su ficha, con el rol «Empleado»

Tarjeta: <https://trello.com/c/HHg3Rgan> · Rama: `feature/hr-employee-access` · Clase: compleja · Fecha: 2026-12-13

Pedido literal (tarjeta): «hoy se invita el miembro, se crea el empleado y se vincula a mano. Se necesita una sola acción que
invite con el rol «Empleado» y deje el vínculo, para que el empleado pueda pedir vacaciones e incapacidades».

Contrato aprobado por el owner (2026-12-13):

- Ruta: `POST /api/v1/tenants/{tenantId}/hr/employees/{employeeId}/access`, pide `hr.employee.manage` y `advisorship.invite`.
  Invita al «Correo del trabajo» de la ficha y deja `MemberId` puesto.
- Rol «Empleado»: plantilla de rol con módulo `hr` (mismo mecanismo que `warehouse_operator`), con el permiso nuevo
  `payroll.request.own`; `admin` también lo lleva.
- Errores: `hr.employee.member_taken` y `hr.employee.member_invalid` (ya existen); ficha sin correo de trabajo, 422
  `validation.failed` en `workEmail`.
- Lo que no cambia: el vínculo manual de miembro y la invitación actual desde Miembros.

## 1. Qué y por qué

Criterios de aceptación (copiados de la tarjeta):

- Al activar `hr` el tenant queda con el rol «Empleado»; los tenants con `hr` ya activo lo reciben al arrancar.
- `POST …/access` crea la invitación con ese rol y la ficha queda vinculada.
- Sin alguno de los dos permisos responde 403; en otro tenant, 403.
- Quien tiene solo el rol «Empleado» no puede leer RRHH ni nómina.

Fuera de esta rebanada: saldo (2), solicitudes (3 a 6), avisos (7). Habilita: <https://trello.com/c/k7pOtWNP>.

Prototipo: https://claude.ai/artifact/9aLugfXb6u3tkA2YrKqRcq, mesas `1-ficha-dar-acceso`, `1b-ficha-con-acceso`. Recorrido: `1-ficha-dar-acceso`: ficha del empleado, «Dar acceso» (invita y vincula) o «Vincular un miembro». `1b-ficha-con-acceso`: invitación pendiente, «Reenviar invitación»; (saldo de vacaciones es rebanada 2).

Necesidad: https://trello.com/c/ITycnRyH (rebanada 1 de 7).

Evidencia: API

## 2. Diseño

### Términos

| Término | En código | Nota |
|---|---|---|
| **Empleado** | `Employee` | Persona con ficha en RRHH. (nuevo en `docs/glosario.md`) |
| Rol «Empleado» | `RoleTemplateKeys.Employee = "employee"` | Plantilla de rol con módulo `hr`; no confundir con el término: el rol es lo que la membresía concede |
| Correo del trabajo | `Employee.WorkEmail` / `workEmail` | El correo al que va la invitación |
| Miembro / membresía | `Membership` (Tenancy), `MemberId` en Hr | Existe desde que se invita: `Membership.Invite` crea la fila en `Invited` con su `MembershipId` |

### Lo verificado en el código

- `advisorship.invite` existe: `TenancyPermissions.AdvisorshipInvite` (`src/Modules/Tenancy/Modules.Tenancy.Application/TenancyPermissions.cs`).
  `InviteMemberHandler.EnsureAuthorized` lo revalida.
- La invitación crea la membresía **antes** de aceptarla: `InviteMemberHandler` llama `Membership.Invite(MembershipId.New(), …)`,
  la guarda en `Invited` y devuelve `MembershipDto.Id`. Hay `MemberId` desde el primer momento.
- Reinvitar es idempotente por correo: una invitación viva o una membresía activa son no-op (devuelve la existente, sin cambiar
  roles ni mandar correo); una vencida, `Expired` o `Removed` se renueva con los roles pedidos; una `Suspended` responde 422
  `tenancy.membership.not_reinvitable`.
- Plantilla con módulo: `RoleTemplate(…, RequiredModule)` en `AuthorizationRegistration`, sembrada por
  `TenantRolesModuleActivation` (`ITenantModulesActivated`) al prender el módulo y por `TenantRoleSeeder.SeedMissingAsync` al
  arrancar, con marca en `authorization.role_template_seeds`. Mecanismo genérico: no hace falta código nuevo de siembra.
- **`payroll.request.own` con `hr` y sin `payroll`:** `payroll` depende de `hr` (`TenantModuleKeys.Dependencies`). Un permiso
  de nómina lleva `RequiredModules: [Payroll]` como los otros cuatro, así que con `hr` prendido y `payroll` apagado el rol
  «Empleado» existe pero no concede nada ofrecido: `RoleAssignability` lo marca no asignable y `InviteMemberHandler` responde
  422 `tenancy.membership.role_unavailable`. Ver «Desviaciones».

### Piezas, capa y patrón

| Pieza | Módulo / capa | Patrón del repo |
|---|---|---|
| `PayrollPermissions.RequestOwn = "payroll.request.own"` | Payroll.Application | Constante de permiso (`PayrollPermissions`) |
| `PermissionDefinition` de `payroll.request.own`, `RequiredModules: [Payroll]`, `Shape = new("payroll.request", "Solicitudes del empleado", "use")` | Bootstrapper `PayrollRegistration.AddPayrollModulePermissions` | «Un permiso nuevo necesita dos mitades» |
| Política `payroll.request.own` | Bootstrapper `PayrollRegistration.AddPayrollModulePolicies` | Segunda mitad del permiso; sin ella, 500 |
| `admin` lleva `payroll.request.own` | Bootstrapper `AuthorizationRegistration` (lista del rol `admin`) | Toda plantilla es subconjunto de `admin` |
| `RoleTemplateKeys.Employee = "employee"` y la plantilla `RoleTemplate(Employee, "Empleado", "Pide vacaciones e incapacidades y consulta las suyas.", [PayrollPermissions.RequestOwn], ModuleKeys.Hr)` | Authorization.Application / Bootstrapper `AuthorizationRegistration` | Plantillas de rol con módulo (spec 2026-11-28) |
| `HrMemberStatus` (enum `Active`, `Pending`, `Suspended`, `Removed`) y su campo en `HrMemberRef` | Hr.Application `IHrMemberDirectory.cs` | Puerto hacia Tenancy |
| `IHrMemberDirectory.FindByEmailAsync(tenantId, email)` | Hr.Application (puerto) / Bootstrapper `HrMemberDirectory` (adaptador) | Puerto propio de Hr con adaptador en Bootstrapper |
| `IHrMemberInvitations.InviteEmployeeAsync(…)` | Hr.Application (puerto) / Bootstrapper `HrMemberInvitations` (adaptador que corre `ICommandHandler<InviteMemberCommand, MembershipDto>`) | Adaptador que corre el caso de uso de otro módulo entero (`ShopifySetupCompanies` → `CreateCompanyCommand`) |
| `MemberRefDto.InvitationPending` | Hr.Application `HrDtos.cs` | BFF: la ficha 1b dibuja «invitación pendiente» sin conocer los estados de Tenancy |
| `GrantEmployeeAccessCommand` / `GrantEmployeeAccessHandler` | Hr.Application `GrantEmployeeAccess.cs` | Caso de uso de Hr con `HrAuthorization`, `ActivityWriter`, `IHrAuditPublisher`, `EmployeeDetailComposer` (`UpdateEmployeeHandler`) |
| `POST /employees/{employeeId:guid}/access` | Hr.Api `HrEndpoints.cs` | `.RequireAuthorization(a, b)` con dos políticas (`MedicalExamEndpoints`) |

### Comportamiento del caso de uso, en orden

`GrantEmployeeAccessHandler.HandleAsync(GrantEmployeeAccessCommand(TenantId, EmployeeId, CorrelationId))`:

1. `HrAuthorization.EnsureAsync(…, HrPermissions.EmployeeRead, HrPermissions.EmployeeManage, TenancyPermissions.AdvisorshipInvite)`:
   tenant de la ruta distinto del activo o un permiso faltante → 403 `authorization.denied`; `hr` apagado → 403
   `tenancy.module_not_enabled`. `EmployeeRead` va por D-1 de RRHH («cada `manage` exige también su `read`», igual que
   `UpdateEmployeeHandler`); la ruta exige sólo los dos del contrato.
2. Carga el empleado por `(tenantId, employeeId)`; no está → 404 `hr.employee.not_found` (`HrNotFound.Employee`).
3. `WorkEmail` vacío o en blanco → `HrFieldErrors.Throw("workEmail", "La ficha no tiene correo del trabajo: agrégalo para dar acceso.")`
   (422 `validation.failed`, `errors.workEmail`).
4. `existing = members.FindByEmailAsync(tenantId, workEmail)`: la membresía del tenant de ese correo, en cualquier estado, o `null`.
5. `existing.Status == Suspended` → 422 `hr.employee.member_invalid` (antes de tocar Tenancy: sin esto saldría
   `tenancy.membership.not_reinvitable`).
6. **Ficha ya vinculada** (`employee.MemberId` no nulo) y `existing?.MemberId != employee.MemberId` → 409
   `hr.employee.member_taken` («La ficha ya está vinculada a otra persona.»): el correo del trabajo no es el de la persona
   vinculada. No se invita a nadie.
7. **Correo vinculado a otro empleado**: `existing` no nulo, `existing.MemberId != employee.MemberId` y
   `employees.ListLinkedMemberIdsAsync(tenantId)` lo contiene → 409 `hr.employee.member_taken` («Esa persona ya está vinculada a
   otro empleado.», el mismo texto de `HrUnitOfWork`). No se invita a nadie. El índice `IX_employees_tenant_member_id` sigue
   siendo la red para la carrera.
8. `memberId = invitations.InviteEmployeeAsync(tenantId, workEmail, $"{FirstName} {LastName}", correlationId)`. El adaptador corre
   `InviteMemberHandler` entero con `Roles = [RoleTemplateKeys.Employee]` y `AdvisorCode = null`, así que valida rol asignable
   (`role_unavailable`), techo de privilegios (`authorization.role.exceeds_own_permissions`), audita
   `tenancy.membership.invited` y deja el correo en el outbox, en su propia transacción. Sus excepciones salen tal cual.
9. Si `employee.MemberId != memberId`: `before = EmployeeRules.ProfileOf(employee)`, `after = before with { MemberId = memberId }`,
   nombres por `members.FindAsync`, `HrConflicts.Run(() => employee.UpdateProfile(after, now))`, historial
   `HrActivityAction.PersonalDataUpdated` / `HrActivityCategory.Personal` con `ActivityChanges.Diff` (cambia `memberId`), auditoría
   `HrAuditActions.EmployeeUpdated` con el campo `memberId`, `unitOfWork.SaveChangesAsync`. Es exactamente lo que deja el vínculo
   manual por `PUT /employees/{id}`.
   Si ya era igual (reenviar): no toca Hr ni guarda.
10. Responde 200 con `EmployeeDetailDto` (`composer.ComposeAsync(employee, HasPermission(ContractRead), today)`): la pantalla
    repinta la ficha con `member.invitationPending`.

### Casos que pide la tarjeta

- **Ficha que ya tiene `MemberId`:** si el correo del trabajo es el de esa membresía, es «Reenviar invitación»: corre la
  invitación otra vez y responde 200 sin tocar Hr. Tenancy decide: vencida, `Expired` o `Removed` se renueva y se manda el
  correo; viva o activa es no-op. Si es otro correo (o nadie), 409 `hr.employee.member_taken`.
- **Correo que ya es miembro activo del tenant:** se vincula y sus roles no cambian (la invitación es no-op para una activa).
  Agregarle el rol «Empleado» exigiría `advisorship.manage` y un caso de uso de roles que el contrato no pide.
- **Invitación pendiente:** se reusa (no-op si está viva, renovada si venció) y se vincula esa membresía; `InvitationPending`
  queda en `true` hasta que la persona acepte.
- **Atomicidad entre módulos:** sin compensación, como el alta de tenant (`RegistrationEndpoints`). Primero se validan en Hr
  todos los rechazos posibles (pasos 1 a 7), después se invita (transacción de Tenancy) y al final se vincula (transacción de
  Hr). Si el guardado de Hr falla (412 por la versión del empleado, o la carrera del índice), queda una invitación sin vínculo;
  repetir `POST …/access` es seguro porque la invitación es idempotente por correo y el paso 9 vincula esa misma membresía.
- **Aislamiento de tenant:** doble capa. Ruta `{tenantId:guid}` con las dos políticas, y `HrAuthorization` revalida tenant y
  permisos antes de tocar el repositorio (403, nunca 404). `FindByEmailAsync`, `FindAsync` y `ListLinkedMemberIdsAsync` filtran
  por tenant; `InviteMemberHandler` también compara el tenant del comando con el de la sesión.
- **Auditoría:** Tenancy audita `tenancy.membership.invited` atómico con la invitación (`IAuditRecorder`); Hr publica
  `hr.employee.updated` por outbox (`IHrAuditPublisher`) y escribe el historial de la ficha en la misma transacción del vínculo.
  Sin acción nueva: el vínculo se registra igual que el manual.

### Alternativas descartadas

- **Camino corto: que Hr construya `InviteMemberCommand` y llame al handler de Tenancy desde Application.** Acopla Hr al caso de
  uso de otro módulo y al assembly de Authorization (la clave `employee`); el repo cruza módulos por puerto con adaptador en
  Bootstrapper (`ShopifySetupCompanies`).
- **Copiar la lógica de invitar en el adaptador (aprovisionar usuario, crear `Membership`).** Duplica `InviteMemberHandler` y
  se salta el techo de privilegios, la validación del rol y la auditoría.
- **`payroll.request.own` con `RequiredModules: [Hr]`** para que el rol se pueda invitar sin `payroll`. Rompe la regla de los
  permisos de nómina (`CompositionRootTests.ThePayrollPermissionsRequireThePayrollModuleAndGoOnlyToAdmin` describe el criterio)
  y dejaría pasar las rutas de `/payroll` de las rebanadas 3+ con `payroll` apagado.
- **Plantilla con módulo `payroll`.** Contradice el contrato aprobado («nace al activar `hr`»).
- **Acción nueva en el historial (`AccessGranted`) o auditoría nueva.** El vínculo ya tiene su registro (`memberId` en
  `PersonalDataUpdated`/`hr.employee.updated`); un valor nuevo del enum no aporta y exige revisar su persistencia.
- **Agregar el rol «Empleado» a un miembro activo.** Pide un permiso que el contrato no da (`advisorship.manage`).
- **Duplicar los helpers de `WarehouseRoleTemplatesTests` en la clase de prueba nueva.** Se extraen a un soporte compartido.

### Desviaciones del contrato aprobado (se registran en el comentario de cierre)

1. **Con `hr` prendido y `payroll` apagado, `POST …/access` responde 422 `tenancy.membership.role_unavailable`** (código
   existente de Tenancy, no listado en el contrato). El rol «Empleado» se siembra al prender `hr`, como pide el contrato, pero
   su único permiso es de nómina y el repo enmascara los permisos por módulo. Lo cubre la prueba
   `TheEmployeeRoleIsNotAssignableWithoutPayroll`.
2. **Quien tiene los dos permisos del contrato pero no `payroll.request.own` recibe 403 `authorization.role.exceeds_own_permissions`**
   (techo de privilegios de `InviteMemberHandler`, spec 2026-12-11). `admin` lo lleva.
3. **Campo nuevo en la respuesta de la ficha:** `member.invitationPending` (`MemberRefDto`), aditivo, para la mesa 1b.
4. **«Reenviar invitación» con una invitación viva no manda un correo nuevo:** `InviteMemberHandler` lo hace no-op a propósito
   y el contrato dice que la invitación de Miembros no cambia. Sólo reenvía una vencida, `Expired` o `Removed`.
5. **El caso de uso exige también `hr.employee.read`** (D-1 de RRHH), además de los dos permisos de la ruta.

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
|---|---|
| Constante y definición del permiso, política | `src/Bootstrapper/Registration/PayrollRegistration.cs` (`PeriodRead`) |
| Plantilla con módulo | `src/Bootstrapper/Registration/AuthorizationRegistration.cs` (`RoleTemplateKeys.WarehouseOperator`) |
| Clave de plantilla | `src/Modules/Authorization/Modules.Authorization.Application/RoleTemplate.cs` |
| Adaptador que corre el caso de uso de otro módulo | `src/Bootstrapper/ShopifySetupCompanies.cs` |
| Búsqueda de membresía por usuario | `src/Bootstrapper/HrMemberDirectory.cs` (`FindBySubjectAsync`) |
| Usuario por correo | `IUserDirectory.FindUserIdByEmailAsync` (`src/Modules/Identity/Modules.Identity.Application/IUserDirectory.cs`) |
| Caso de uso con vínculo, historial y auditoría | `src/Modules/Hr/Modules.Hr.Application/UpdateEmployee.cs` |
| Error de campo sin validador de cuerpo | `EmployeeRules.EnsureBirthDate` (`HrFieldErrors.Throw`) |
| Endpoint `POST` que devuelve la ficha | `HrEndpoints.DeactivateEmployeeAsync` (`src/Modules/Hr/Modules.Hr.Api/HrEndpoints.cs`) |
| Ruta con dos políticas | `src/Modules/Hr/Modules.Hr.Api/MedicalExamEndpoints.cs` |
| Pruebas de la plantilla | `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/WarehouseRoleTemplatesTests.cs` |
| Pruebas de API de Hr | `tests/Modules/Hr/Modules.Hr.IntegrationTests/EmployeeApiTests.cs` (`AnAlreadyLinkedMemberIs409MemberTaken`) |
| Evidencia | `ApiEvidence.WriteAsync` en `tests/Modules/Hr/Modules.Hr.IntegrationTests/EmployeeImportApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: BFF (el motivo de `InvitationPending` va en el DTO), aislamiento de tenant en doble capa (403,
  nunca 404), «un permiso nuevo necesita dos mitades», ningún status armado a mano, auditoría y outbox en la misma transacción.
- `CLAUDE.md` § Reglas duras: TDD con evidencia literal de RED y GREEN, no inventar códigos, commits con `Session:` y
  `Co-Authored-By:`, `docs/estado.md` no se toca en la rama.
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición (nunca `Set-Content`), rutas absolutas del worktree,
  `git status --short` también en el checkout principal.
- `.claude/rules/tenancy-y-servicios.md`: plantillas con módulo y su marca, «un permiso nuevo en una plantilla sólo llega a los
  tenants nuevos», `RoleAssignability` (no copiarla en un handler), techo de privilegios (`StubPermissions.Admin` en las pruebas
  que conceden; no cambiar el default del stub), «una prueba que invite un rol de módulo prende el módulo antes».
- `.claude/rules/rrhh.md`: no aplica a esta tarjeta en lo que dice (documentos); se carga al tocar `src/Modules/Hr/**`.
- `.claude/rules/pruebas-y-entorno-local.md`: harness y stub de auth en las pruebas de integración.
- `qcode-dev-ai` `docs/atajos.md` y `docs/evidencia.md`.

## 5. Archivos

Producción:

- `src/Modules/Payroll/Modules.Payroll.Application/PayrollPermissions.cs` — constante `RequestOwn`.
- `src/Bootstrapper/Registration/PayrollRegistration.cs` — definición y política de `payroll.request.own`.
- `src/Modules/Authorization/Modules.Authorization.Application/RoleTemplate.cs` — `RoleTemplateKeys.Employee`.
- `src/Bootstrapper/Registration/AuthorizationRegistration.cs` — `admin` lleva el permiso; plantilla «Empleado» con módulo `hr`.
- `src/Modules/Hr/Modules.Hr.Application/IHrMemberDirectory.cs` — `HrMemberStatus`, campo `Status` en `HrMemberRef`, `FindByEmailAsync`.
- `src/Modules/Hr/Modules.Hr.Application/IHrMemberInvitations.cs` (nuevo) — puerto para invitar con el rol «Empleado».
- `src/Bootstrapper/HrMemberDirectory.cs` — mapea `Status`, implementa `FindByEmailAsync`.
- `src/Bootstrapper/HrMemberInvitations.cs` (nuevo) — adaptador que corre `InviteMemberHandler`.
- `src/Bootstrapper/Registration/HrRegistration.cs` — registra el adaptador y el handler.
- `src/Modules/Hr/Modules.Hr.Application/HrDtos.cs` — `MemberRefDto.InvitationPending` con su nota BFF.
- `src/Modules/Hr/Modules.Hr.Application/EmployeeDetailComposer.cs` — llena `InvitationPending`.
- `src/Modules/Hr/Modules.Hr.Application/ListAvailableMembers.cs` — llena `InvitationPending` (siempre `false`: lista activas).
- `src/Modules/Hr/Modules.Hr.Application/GrantEmployeeAccess.cs` (nuevo) — comando y handler.
- `src/Modules/Hr/Modules.Hr.Api/HrEndpoints.cs` — ruta `POST /employees/{employeeId:guid}/access`.
- `docs/glosario.md` — término **Empleado** (`Employee`).
- `.claude/rules/tenancy-y-servicios.md` — la plantilla `employee` (módulo `hr`) en la lista de plantillas con módulo, y el 422 sin `payroll`.

Pruebas:

- `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` — cuenta de permisos, plantillas y pruebas nuevas del permiso y la plantilla.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/RoleTemplateTestSupport.cs` (nuevo) — helpers extraídos de `WarehouseRoleTemplatesTests`.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/WarehouseRoleTemplatesTests.cs` — usa el soporte extraído, sin cambiar sus casos.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/EmployeeRoleTemplateTests.cs` (nuevo) — siembra del rol y lo que concede.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantRoleSeedingTests.cs` — la lista de roles del arranque suma `employee`.
- `tests/Modules/Hr/Modules.Hr.IntegrationTests/HrMemberDirectoryAdapterTests.cs` — `FindByEmailAsync` y `Status`.
- `tests/Modules/Hr/Modules.Hr.IntegrationTests/EmployeeAccessApiTests.cs` (nuevo) — el endpoint, sus errores y la evidencia.
- `tests/Modules/Hr/Modules.Hr.UnitTests/ActivityWriterTests.cs`, `tests/Modules/Hr/Modules.Hr.UnitTests/LegalParameterWriterTests.cs` — sólo el argumento nuevo de `HrMemberRef` para que compilen.

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por paso. RED de compilación con la salida del build; la integración se
corre filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`, con `-e DOCKER_HOST=npipe://./pipe/kiri` en Windows) y la
clase completa una vez al final del bloque. El gate no lo corre el implementador.

### Bloque A — permiso, plantilla y siembra

**A1. Permiso `payroll.request.own` (criterio 4, base de 1 y 2).**
RED: en `CompositionRootTests`, prueba nueva `ThePayrollRequestOwnPermissionRequiresPayrollAndGoesToAdmin`: la definición de
`PayrollPermissions.RequestOwn` tiene `Category == "Nómina"`, `RequiredModules == [ModuleKeys.Payroll]`,
`Shape == ("payroll.request", "Solicitudes del empleado", "use")`, `RiskLevel == "low"`, está en `FactoryPermissions(provider, "admin")`
y no en `advisor`, `billing` ni `cashier`. Sube `PermissionDiscoveryFindsEveryPermissionConstant` de 146 a 147 con su línea de
comentario («+ el de las solicitudes propias del empleado (payroll.request.own, spec 2026-12-13)»). RED = no compila
(`RequestOwn` no existe).
GREEN: `public const string RequestOwn = "payroll.request.own";` en `PayrollPermissions` (comentario: lo tiene el rol «Empleado»;
sólo ve lo suyo, por eso no sigue la regla «sólo admin» de los otros cuatro). En `AddPayrollModulePermissions`:
`new PermissionDefinition(PayrollPermissions.RequestOwn, "Pedir vacaciones e incapacidades", "Permite al empleado vinculado pedir sus vacaciones e incapacidades y ver las suyas.", "Nómina", "low", RequiredModules: [ModuleKeys.Payroll]) { Shape = new("payroll.request", "Solicitudes del empleado", "use") }`.
En `AddPayrollModulePolicies`: `.AddPolicy(PayrollPermissions.RequestOwn, policy => AddPermissionRequirement(policy, PayrollPermissions.RequestOwn))`.
En la lista de `admin` de `AuthorizationRegistration`, después de `PayrollPermissions.SettingsManage`, `PayrollPermissions.RequestOwn`.

**A2. Plantilla «Empleado» con módulo `hr` (criterio 1).** Se hace después de A3: su RED incluye las pruebas de integración
de A4, que usan el soporte extraído.
RED: en `CompositionRootTests`, prueba nueva `TheEmployeeTemplateCarriesOnlyPayrollRequestOwnAndRequiresTheHrModule`: la plantilla
`RoleTemplateKeys.Employee` tiene `DisplayName == "Empleado"`, `Permissions == [PayrollPermissions.RequestOwn]` y
`RequiredModule == ModuleKeys.Hr`. Renombra `TheSevenTemplatesAreRegisteredWithTheirNames` a
`TheEightTemplatesAreRegisteredWithTheirNames` y suma `(RoleTemplateKeys.Employee, "Empleado")` entre `Cashier` y
`SchedulingManager`. En `TheWarehouseTemplatesCarryExactlyTheAgreedPermissionsAndRequireTheWmsModule`, el `Assert.All` final
excluye también `RoleTemplateKeys.Employee` y su resumen dice «las otras cinco no llevan módulo; la de Empleado lleva `hr`».
`SystemRoleKeysTests` suma `Assert.Equal("employee", RoleTemplateKeys.Employee)`. RED = no compila. En el mismo RED se
escriben las pruebas de A4 usando el literal `"employee"` (no la constante), y se corre
`TurningOnHrCreatesTheEmployeeRoleForAnExistingTenant` en rojo antes del GREEN.
GREEN: `public const string Employee = "employee";` en `RoleTemplateKeys` (resumen: «RRHH (spec 2026-12-13): se siembra al
prender `hr`»). En `AuthorizationRegistration`, después de la plantilla del operario:
`services.AddSingleton(new RoleTemplate(RoleTemplateKeys.Employee, "Empleado", "Pide vacaciones e incapacidades y consulta las suyas.", [PayrollPermissions.RequestOwn], ModuleKeys.Hr));`
con comentario: se siembra al prender `hr` (contrato del owner 2026-12-13); su permiso es de nómina, así que sin `payroll` el rol
existe pero no es asignable (`RoleAssignability`).

**A3. Soporte de pruebas de plantillas (refactor sin cambio de comportamiento).**
Mueve de `WarehouseRoleTemplatesTests` a `RoleTemplateTestSupport.cs` (`internal static class RoleTemplateTestSupport`, mismo
namespace): `OperatorTenantId`, `OperatorConsolePermissions`, `ManagerPermissions`, `Ct`, `RegisterAsync`, `ChangeModuleAsync`,
`ListRolesAsync`, `AddActiveMemberAsync(WebApplicationFactory<Program> factory, string connectionString, Registered tenant, IReadOnlyCollection<string> roles)`,
`ResolveAsync`, `MemberClientAsync`, `StubClient`,
`InsertTenantAsync(WebApplicationFactory<Program> factory, IReadOnlyCollection<TenantModuleKey> modules)`, los records
`Registered`, `MemberPayload`, `RolePayload` (como `internal sealed record`) y la fábrica renombrada
`internal sealed class RoleTemplatesFactory(string connectionString) : WebApplicationFactory<Program>`. `WarehouseRoleTemplatesTests`
conserva sus casos, `IsWarehouse`, `CreateWarehouseAsync`, `CountAsync` y sus constantes de permisos de bodega, y llama
`InsertTenantAsync(factory, withWms ? TenantModuleKeys.All : TenantModuleKeys.All.Where(k => k != TenantModuleKeys.Wms).ToArray())`.
Verificación: build, y `WarehouseRoleTemplatesTests` completa en verde (mismo resultado que antes del cambio).

**A4. Siembra del rol y lo que concede (criterios 1 y 4).**
RED: `EmployeeRoleTemplateTests(OwnTenancyHost host) : IClassFixture<OwnTenancyHost>`, con el soporte de A3:
- `TurningOnHrCreatesTheEmployeeRoleForAnExistingTenant`: registra un tenant, sin rol `employee`; prende `companies` (si no
  está) y `hr` con `ChangeModuleAsync`; `ListRolesAsync` trae exactamente un `employee`, `IsSystem == false`,
  `DisplayName == "Empleado"`, `Permissions == ["payroll.request.own"]`.
- `ATenantWithoutHrHasNoEmployeeRole`: registra y prende `pos`; ningún rol `employee`.
- `StartupSeedsTheEmployeeRoleOfATenantThatAlreadyHasHr`: base propia (`StartDatabaseAsync`), primer host inserta un tenant con
  todos los módulos y otro sin `hr` ni `payroll`; un segundo host lista `employee` en el primero y no en el segundo; un tercer
  arranque no lo duplica.
- `AMemberWithOnlyTheEmployeeRoleCannotReadHrNorPayroll`: prende `companies`, `hr` y `payroll`; `AddActiveMemberAsync` con
  `["employee"]`; `ResolveAsync` devuelve exactamente `["payroll.request.own"]`; con `MemberClientAsync`,
  `GET /api/v1/tenants/{t}/hr/employees` → 403 y `GET /api/v1/tenants/{t}/payroll/companies` → 403.
- `TheEmployeeRoleIsNotAssignableWithoutPayroll`: prende `companies` y `hr` sin `payroll`; invitar con `["employee"]` y
  `StubPermissions.Admin` → 422 con `tenancy.membership.role_unavailable` (desviación 1).
En `TenantRoleSeedingTests.StartupSeedsAnExistingTenantWithoutMarker`, la lista esperada suma `"employee"` (orden ordinal:
después de `cashier`) y el comentario nombra la plantilla de `hr`.
RED: es el de A2 (las pruebas se escriben antes de la plantilla; falla por ausencia del rol `employee`).
GREEN: el de A2; no hay código de siembra nuevo. Al final del bloque corren completas `EmployeeRoleTemplateTests`,
`WarehouseRoleTemplatesTests` y `TenantRoleSeedingTests`, y `CompositionRootTests`. Orden de commits del bloque: A1, A3, A2+A4.

### Bloque B — puertos de Hr hacia Tenancy

**B1. Estado de la membresía en `HrMemberRef` y `InvitationPending` en la ficha.**
RED: en `HrMemberDirectoryAdapterTests`, `FindReportsThePendingStatusOfAnInvitedMembership` (una membresía `Invited`
sembrada con `Membership.Invite` sale con `Status == HrMemberStatus.Pending` e `IsActive == false`) y
`FindReportsTheSuspendedStatus` (activa y luego `Suspend` → `Suspended`). RED = no compila (`Status` no existe).
GREEN: en `IHrMemberDirectory.cs`, `public enum HrMemberStatus { Active, Pending, Suspended, Removed }` y
`public sealed record HrMemberRef(Guid MemberId, string DisplayName, bool IsActive, HrMemberStatus Status);`. En
`HrMemberDirectory.ToRefsAsync`, `Status` por estado: `Active` → `Active`; `Invited` o `Expired` → `Pending`; `Suspended` →
`Suspended`; `Removed` → `Removed`. `MemberRefDto(Guid MemberId, string DisplayName, bool IsActive, bool InvitationPending)` con
nota BFF: «la ficha dibuja "invitación pendiente" y "Reenviar invitación" (mesa 1b) sin conocer los estados de Tenancy; vencida
cuenta como pendiente porque la persona todavía no entró». `EmployeeDetailComposer` pasa `resolved.Status == HrMemberStatus.Pending`
(y `false` en la membresía desconocida); `ListAvailableMembers` pasa `false`. Los dos unitarios de Hr pasan `HrMemberStatus.Active`.

**B2. `FindByEmailAsync`.**
RED: en `HrMemberDirectoryAdapterTests`, `FindByEmailReturnsTheMembershipOfThatEmailInTheTenant` (sembrada en el tenant A con
`ana@example.com`: la encuentra en A con su `MemberId`; en el tenant B devuelve `null`) y
`FindByEmailOfAnUnknownEmailIsNull`. RED = no compila.
GREEN: en el puerto, `Task<HrMemberRef?> FindByEmailAsync(Guid tenantId, string email, CancellationToken cancellationToken);`
(resumen: la membresía del tenant del usuario de ese correo, en cualquier estado; `null` si no hay usuario o no es miembro). En
el adaptador: `users.FindUserIdByEmailAsync(email)`; `null` → `null`; si no, el mismo cuerpo de `FindBySubjectAsync(tenantId, userId)`
(llámalo).

**B3. Puerto y adaptador para invitar.**
Sin prueba propia: lo ejercitan las pruebas de C2 (es un adaptador sin lógica, como `ShopifySetupCompanies`, que tampoco tiene
unitaria).
`IHrMemberInvitations.cs`:
```csharp
/// <summary>Puerto hacia la invitación de miembros de Tenancy (spec 2026-12-13); el adaptador vive en Bootstrapper.</summary>
public interface IHrMemberInvitations
{
    /// <summary>Invita al correo con el rol «Empleado» y devuelve el id de la membresía (nueva, renovada o la que ya había).
    /// Corre el caso de uso de Tenancy entero: sus rechazos salen tal cual.</summary>
    Task<Guid> InviteEmployeeAsync(Guid tenantId, string email, string displayName, string correlationId, CancellationToken cancellationToken);
}
```
`src/Bootstrapper/HrMemberInvitations.cs`: `internal sealed class HrMemberInvitations(ICommandHandler<InviteMemberCommand, MembershipDto> invite) : IHrMemberInvitations`,
que llama `invite.HandleAsync(new InviteMemberCommand(new TenantId(tenantId), email, Name(displayName), null, [RoleTemplateKeys.Employee], correlationId), ct)`
y devuelve `membership.Id.Value`. `Name` recorta y corta a `Membership.DisplayNameMaxLength` (los nombres de Hr suman hasta 201;
el validador de Tenancy rechazaría más de 150 con un campo que la ficha no tiene). En `HrRegistration`, junto a
`IHrMemberDirectory`: `services.AddScoped<Modules.Hr.Application.IHrMemberInvitations, HrMemberInvitations>();`.

### Bloque C — caso de uso, endpoint, evidencia y documentación

**C1. Comando, handler y ruta.**
RED: crea `EmployeeAccessApiTests` (`IClassFixture<HrApiFixture>`) con el primer caso de C2. La prueba entra por la URL, así
que compila y falla en ejecución porque la ruta no existe (404 o 405); copia la salida literal.
GREEN:
- `GrantEmployeeAccess.cs`: `public sealed record GrantEmployeeAccessCommand(Guid TenantId, Guid EmployeeId, string CorrelationId) : ICommand<EmployeeDetailDto>;`
  y `public sealed class GrantEmployeeAccessHandler(IExecutionContext executionContext, ITenantModules tenantModules, ITenantClock tenantClock, IEmployeeRepository employees, IHrMemberDirectory members, IHrMemberInvitations invitations, ActivityWriter activity, IHrUnitOfWork unitOfWork, IHrAuditPublisher auditPublisher, EmployeeDetailComposer composer) : ICommandHandler<GrantEmployeeAccessCommand, EmployeeDetailDto>`
  con los pasos 1 a 10 de § 2, en ese orden. Los 409 de los pasos 6 y 7 son `new ResourceConflictException(HrErrorCodes.MemberTaken, <texto>)`;
  el 422 del paso 5 es `new HrDomainException(HrErrorCodes.MemberInvalid, "The member does not exist in this tenant or is not active.")`.
- `HrEndpoints`: después de `/deactivate`,
  `group.MapPost("/employees/{employeeId:guid}/access", GrantEmployeeAccessAsync).RequireAuthorization(HrPermissions.EmployeeManage, TenancyPermissions.AdvisorshipInvite).Produces<EmployeeDetailDto>().ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(412).ProducesProblem(422);`
  con comentario del contrato, y
  `GrantEmployeeAccessAsync(Guid tenantId, Guid employeeId, HttpContext httpContext, IRequestDispatcher dispatcher, CancellationToken ct) => Results.Ok(await dispatcher.SendAsync(new GrantEmployeeAccessCommand(tenantId, employeeId, httpContext.TraceIdentifier), ct));`
- `HrRegistration.AddHrModule`: `services.AddScoped<ICommandHandler<Modules.Hr.Application.GrantEmployeeAccessCommand, EmployeeDetailDto>, Modules.Hr.Application.GrantEmployeeAccessHandler>();`

**C2. Casos del endpoint (criterios 2 y 3).** Cada prueba siembra el tenant con `NewTenantAsync` (todos los módulos), siembra el
rol con `ITenantRoleSeeder.SeedModuleTemplatesAsync(tenant.Id, [TenantModuleKeys.Hr], ct)` (helper privado
`SeedEmployeeRoleAsync`), contrata con `HireBody` + `body["workEmail"] = "ana.trabajo@example.com"` y llama con
`tenant.Client(Granting)`, donde `Granting = [.. HrApiSeeds.AllPermissions, "advisorship.invite", "payroll.request.own"]`.
Se escriben una a una, cada una en rojo antes de su parte del handler:
- `GrantingAccessInvitesTheWorkEmailWithTheEmployeeRoleAndLinksTheFile`: 200; `employee.member.memberId` no nulo,
  `member.isActive == false`, `member.invitationPending == true`; en `tenancy.memberships` (por `TenancyDbContext`) la fila de
  ese id está en `Invited` con roles `["employee"]`, y su usuario es `ana.trabajo@example.com`; el historial
  (`GET …/activity`) trae `PersonalDataUpdated` con el campo `memberId`. Deja la evidencia
  `EmployeeAccess_dar_acceso_vincula_la_ficha.json` con `ApiEvidence.WriteAsync(name, response.RequestMessage!, null, response)`.
- `GrantingAccessAgainResendsWithoutChangingTheLink`: segunda llamada → 200 con el mismo `memberId`; una sola membresía para
  ese correo.
- `AFileWithoutWorkEmailIs422OnWorkEmail`: sin `workEmail` → 422 `validation.failed` con `errors.workEmail`; ninguna membresía nueva.
- `AWorkEmailAlreadyLinkedToAnotherEmployeeIs409MemberTaken`: `SeedMemberAsync("ana.trabajo@example.com", …, "admin")`, otro
  empleado vinculado a ella con `memberId`; dar acceso a la ficha nueva con ese correo → 409 `hr.employee.member_taken`.
- `AFileLinkedToSomeoneElseIs409MemberTaken`: ficha contratada con `memberId` de un miembro de otro correo y `workEmail` distinto
  → 409 `hr.employee.member_taken`; ninguna membresía nueva para el `workEmail`.
- `ASuspendedMemberIs422MemberInvalid`: miembro del `workEmail` sembrado y suspendido → 422 `hr.employee.member_invalid`.
- `AnActiveMemberIsLinkedWithoutChangingTheirRoles`: `SeedMemberAsync("ana.trabajo@example.com", …, "admin")` → 200, ficha
  vinculada a esa membresía, `invitationPending == false`, sus roles siguen `["admin"]`.
- `WithoutAdvisorshipInviteIs403` y `WithoutEmployeeManageIs403`: cliente sin uno de los dos → 403; ficha sin vincular.
- `AnotherTenantIs403`: cliente del tenant A contra la URL del tenant B (`HrUrl(otro)`) → 403 `authorization.denied`.
- `AnEmployeeOfAnotherTenantIs404`: id de un empleado del tenant B en la ruta del tenant A → 404 `hr.employee.not_found`.

**C3. Documentación.**
`docs/glosario.md`, en orden alfabético (después de «Contra entrega»):
`**Empleado** (`Employee`):` / `Persona con ficha en RRHH.`
`.claude/rules/tenancy-y-servicios.md`: en el párrafo de «Las plantillas con módulo», suma `employee` (módulo `hr`, spec
2026-12-13) y que, sin `payroll`, el rol existe pero invitar con él da `422 tenancy.membership.role_unavailable` porque su único
permiso es de nómina.

Evidencia: un archivo, `EmployeeAccess_dar_acceso_vincula_la_ficha.json`, que deja
`EmployeeAccessApiTests.GrantingAccessInvitesTheWorkEmailWithTheEmployeeRoleAndLinksTheFile` en `TestResults/evidencia` con
`ApiEvidence.WriteAsync` (contrato `{ prueba, peticion, respuesta }` de `docs/evidencia.md`), sólo con datos de seed.

Cobertura de criterios: 1 → A2, A4 (`TurningOnHrCreates…`, `StartupSeeds…`, `TenantRoleSeedingTests`); 2 → C2
(`GrantingAccessInvites…`); 3 → C2 (`Without…Is403`, `AnotherTenantIs403`); 4 → A1, A4 (`AMemberWithOnlyTheEmployeeRole…`).

## 7. Atajos prohibidos

- Llamar `InviteMemberHandler` o construir `InviteMemberCommand` desde `Modules.Hr.Application` (cruce sin puerto).
- Crear la membresía o aprovisionar el usuario a mano en el adaptador en vez de correr el caso de uso de Tenancy.
- Copiar `RoleAssignability` o el techo de privilegios en el handler de Hr, o atrapar `role_unavailable` para traducirlo a otro código.
- Poner `RequiredModules: [Hr]` a `payroll.request.own` para que el rol se pueda invitar sin `payroll`.
- Saltarse la revalidación de tenant y permisos en el handler porque la ruta ya los exige.
- Vincular con un `UPDATE` directo o un setter nuevo en `Employee` en vez de `UpdateProfile` con el perfil de `ProfileOf`.
- Escribir el vínculo sin historial ni auditoría, o con una acción nueva.
- Duplicar los helpers de `WarehouseRoleTemplatesTests` en `EmployeeRoleTemplateTests`.
- Probar sólo el status HTTP: cada caso feliz afirma también la membresía, sus roles y el vínculo.
- Simular `IHrMemberInvitations` o `InviteMemberHandler` en las pruebas de integración (son piezas propias, no bordes).
- Evidencia tomada a mano (un `curl` o una captura del agente).
- Datos reales en una captura o un `.json`: sólo datos de seed.
- Editar `.cs` con `Set-Content`/`Out-File`, o `docs/estado.md` en la rama.

## 8. Lo que queda al criterio del implementador

- Textos de los comentarios y de los `<summary>` (en español, tuteando), y el mensaje en inglés de las excepciones.
- Nombres de los helpers privados de las pruebas y cómo arman los cuerpos, siempre con datos de seed.
- El orden de los `using` y la ubicación exacta de las líneas nuevas dentro de cada bloque de registro, respetando el orden de
  los vecinos.
- Si `RoleTemplateTestSupport` expone la fábrica por un método `Factory(OwnTenancyHost host)` o cada clase la arma con
  `host.Factory(cs => new RoleTemplatesFactory(cs))`.
