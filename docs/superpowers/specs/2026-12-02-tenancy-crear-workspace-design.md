# Crear un workspace desde una sesión activa, con interruptor por tenant — diseño (backend)

Fecha: 2026-12-02. Tarjeta: <https://trello.com/c/ilM5iNZr> (`[backend]`). Tarjeta del frontend que espera:
<https://trello.com/c/v1QmJXwA>. Código leído en `develop` `636777753`; `qep-frontend` leído en su `develop` `3f2b4724`.

**Estado: aprobado por el owner el 2026-12-02, por chat («Aprobado los tres»),** con D-1 a D-6 según la recomendación.

**Cambio del owner, el mismo día, por chat (literal):** «La tarjeta ilM5iNZr	el interruptor debe estar en la consola de la
plataforma». Reemplaza D-2: el interruptor sale de `/settings` del tenant y pasa a la consola de operador (§ 4.3, § 5, § 7, § 9,
§ 10 y § 11 ya lo reflejan). **El contrato de § 4.3 lo aprobó después, el mismo día («aprobado»).**

## 1. Pedido (copia literal)

Decisión del owner, 2026-12-02:

> Cambiar: que pueda activar o desactivar esta opción por tenant, si el tenant lo tiene activo cual quier miembro puede crear un workspace, queda dueño del nuevo workspace. de resto haces lo recomendado

Lo recomendado que aceptó con esa respuesta (comentario en la tarjeta del frontend, 2026-12-02):

> 1. ¿Crear un workspace desde una sesión activa es un caso a soportar? Recomiendo sí, con un endpoint nuevo (por ejemplo `POST /api/v1/tenants`, sin token de Google, que usa la sesión).
> 2. Permiso: «sólo owner y admins». ¿Se mira el rol en alguno de los workspaces existentes del usuario, o el del workspace activo? Recomiendo el del workspace activo.
> 3. ¿El workspace nuevo hereda datos del actual (módulos, plan, región) o nace vacío con los datos del formulario de `/register`? Recomiendo nace con el formulario de `/register`, sin heredar nada.
> 4. Dónde vive la entrada: el menú del email al pie del sidebar (`UserMenu`), como pide el título.

El «sólo owner y admins» del punto 2 lo reemplaza el interruptor; lo que sigue en pie es que se mira **el workspace activo**.

Vocabulario: «workspace» es el nombre de pantalla de un **tenant**. «Tenant de origen» es el activo desde donde se crea.

## 2. Lo verificado en el código

### 2.1 Lo que la tarjeta dice bien

- `POST /api/v1/auth/register-tenant` exige el bearer de Google (o el stub) y mira `Registration:PublicTenantSignupEnabled`
  (`src/Api/RegistrationEndpoints.cs:33-34`, `:59`).
- `RegisterOwnerTenantAsync` guarda tenant, módulos, membresía de owner, auditoría y outbox en un solo `SaveChangesAsync`
  (`TenantRegistrationService.cs:35-94`).
- Nada mapea `/api/v1/tenants` a secas: la única aparición de esa ruta es una prueba de rutas de error
  (`tests/Modules/Platform/Modules.Platform.UnitTests/RequestFailureTests.cs:31`).
- `ActiveTenantResponse` es lo que lee la SPA en `GET /auth/me` (`AuthSessionEndpoints.cs:175`), y `/settings` guarda por
  sección con `sectionETags` (`TenantSettingsEndpoints.cs:54-65`, `:412`).

### 2.2 Lo que la tarjeta dice mal, o no vio

1. **«Un rate limit por usuario» no cabe como política del limitador.** `UseRateLimiter` corre antes de `UseAuthentication`
   (`src/Api/Program.cs:315` y `:324`): ahí no hay usuario con qué particionar. El mismo archivo lo dice (`:151`). Un
   limitador por usuario después de autenticar sería un singleton con estado (como `ApiKeyRateLimiter`), que obliga a tocar
   `tests/ArchitectureTests/…/MultiReplicaInventory.cs`. Se propone un cupo contado en la base (§ 6.3).
2. **Doble clic sin resolver.** Con el contrato de la tarjeta, el segundo request responde `422 tenancy.slug.taken` sobre un
   workspace que la misma persona acaba de crear (§ 6.1).
3. **«En una unidad de trabajo» es cierto sólo hasta el commit.** Después corre `INewTenantProvisioning` en otros
   `DbContext` (`TenantRegistrationService.cs:95`): los roles (`TenantRolesProvisioning`, que no deja subir el fallo) y la
   compra mínima (`QuotationsNewTenantProvisioning`, que **sí** lo deja subir: 500 con el tenant ya creado).
   Además, por eso no sirve envolver `RegisterOwnerTenantAsync` en una transacción externa con candado: el aprovisionamiento
   correría antes del commit y las otras conexiones no verían el tenant.
4. **Sin el claim de tenant, `IExecutionContext.TenantId` lanza y sale 500.** `HttpExecutionContext.cs:21-35`. Pasa con
   cualquier sesión válida sin `X-Tenant-Id`, o sin membresía activa en ese tenant. Como la ruta nueva no lleva política de
   permiso que corte antes, hay que leer el claim primero, como `AuthorizationCatalogEndpoints.cs:46-58`.
5. **`tenancy.settings.updated` no dice si se encendió o se apagó.** `changedFields` es una lista de nombres, sin valores
   (`IAuditRecorder.Record`; `UpdateTenantSettingsSections.cs:272-289`). Sola no cumple el requisito de auditar los dos sentidos.
6. **El comentario de `ITenantRegistration` ya era inexacto** («Sólo es alcanzable cuando el signup público…»,
   `ITenantRegistration.cs:19-23`): `RegisterInvitedTenantAsync`, de la misma interfaz, no mira ese flag (`:45`). Se corrige.
7. **No hay un solo registro público.** El comentario del frontend dice «el backend sólo tiene `register-tenant`»; existe
   también `POST /api/v1/auth/password/register-tenant` (`PasswordAuthEndpoints.cs:18`) y el alta por invitación de mayorista.
   Las dos primeras comparten flag y reglas. Ninguna cambia.
8. **De `tenancy.settings.*.invalid` sólo son alcanzables tres con ese cuerpo:** `display_name`, `time_zone` y `language`. La
   cultura y el formato de fecha son valores fijos del backend (`RegistrationEndpoints.cs:126-128`).
9. **Un `displayName` o un `slug` nulos hoy dan 500 en `register-tenant` con Google** (`Tenant.ValidateSlug` hace
   `value.Trim()` sobre `null`); el registro con contraseña lo cubre a mano (`PasswordAuthEndpoints.cs:246-256`). La ruta
   nueva nace con validador. El defecto viejo queda fuera de esta tarjeta.
10. **El frontend no mapea `tenancy.slug.reserved`** (`qep-frontend/src/features/auth/services/auth.api.ts:263-284`): hoy ese
    422 no marca ningún campo. Es trabajo de su tarjeta.

## 3. Decisiones

### 3.1 Ya las tomó el owner

- **DO-1.** Hay un interruptor **por tenant**. Encendido, **cualquier miembro** activo crea un workspace; no se mira el rol.
- **DO-2.** Quien lo crea queda **dueño** del nuevo.
- **DO-3.** Endpoint nuevo que usa la sesión, sin token de Google. Se mira el workspace activo.
- **DO-4.** Nace con los datos del formulario de `/register` y **no hereda nada** del actual: ni módulos, ni región, ni moneda,
  ni roles, ni miembros, ni mayorista.

### 3.2 Aprobadas el 2026-12-02 (manda la columna «Recomendación»; D-2 cambió después)

| # | Decisión | Recomendación | Alternativa |
|---|---|---|---|
| **D-1** | Ruta | `POST /api/v1/tenants/{tenantId}/workspaces`, con el tenant de origen en la ruta. Es la convención del repo (ruta con `{tenantId:guid}` más revalidación en el handler) y no cambia nada para la pantalla. | `POST /api/v1/tenants`, la de la tarjeta: el origen sale sólo de `X-Tenant-Id`. Sería la primera ruta de negocio de tenant sin el id, y no habría con qué contrastar el header. |
| **D-2** | Quién mueve el interruptor | **Cambiada por el owner (2026-12-02):** el operador de plataforma, desde su consola, con el permiso existente `operator.modules.manage` (§ 4.3). | Lo que se aprobó primero y ya no va: quien tiene `tenancy.settings.update`, en `/settings` del tenant. |
| **D-3** | Valor inicial | **Apagado** en los tenants existentes y en los nuevos. Nadie gana una capacidad sin que el operador la prenda, y en el rollout no hay diferencia con el código viejo. | Encendido para todos. |
| **D-4** | ¿Manda también `Registration:PublicTenantSignupEnabled`? | **No.** Autoriza el interruptor del tenant. Hoy da igual: en producción está en `"true"` (`k8s/prod-configMap.yaml:79`). Consecuencia: si un día se apaga el signup público, los miembros de tenants con el interruptor siguen creando. | Exigir los dos. |
| **D-5** | Módulos del workspace nuevo | Los del signup: los siete de `DefaultForNewTenants` mientras `Entitlements:GrantDefaultModulesOnSignup` sea `true` (`TenantModuleKey.cs`, `TenantModuleDefaults.cs:14-15`). | Ninguno, y la consola los prende. Más control comercial, pero el workspace nace casi vacío y distinto de uno registrado. |
| **D-6** | Tope por persona | **5 workspaces cada 24 horas por usuario**, contando todo tenant del que es dueño creado en esa ventana (§ 6.3). | Otro número, o sin tope. |

Lo demás son decisiones técnicas que este spec ya fija; si alguna no te sirve, responde `CAMBIAR:`.

## 4. Contrato

### 4.1 `POST /api/v1/tenants/{tenantId:guid}/workspaces` (nuevo; forma según D-1)

`{tenantId}` es el tenant de **origen**. Vive en `src/Api` (la raíz de composición), junto a `RegistrationEndpoints`, porque
reusa `ToRegistrationData`, el claim de `QepClaimTypes` y las políticas del limitador.

- **Autenticación:** la cookie de sesión. `RequireAuthorization()` sin permiso: **no hay permiso nuevo ni política nueva.**
- **Headers:** `X-Qep-Client: web` (CSRF, `RequireCsrfHeaderMiddleware`), `X-Tenant-Id` igual al de la ruta, `Content-Type:
  application/json`. Ninguno nuevo: el CORS de hoy alcanza (`CorsServiceCollectionExtensions.cs:48`). Sin `If-Match`.
- **Cuerpo:** `{ displayName, slug, timeZone?, language? }`. Lo ausente o vacío toma lo de `register-tenant`: `America/Bogota`,
  `es-419`, `es-CO`, `dd/MM/yyyy`; país `CO` y moneda `COP`, porque el registro no manda país (§ 8.3).
- **201** con `Location: /api/v1/tenants/{nuevo}/settings` y `{ tenantId, ownerUserId }`, la forma de `RegisterTenantResponse`.
  `tenantId` es el **nuevo**. No emite sesión ni toca la cookie: la que hay sirve para el tenant nuevo.

Errores, en el orden en que se evalúan:

| Estado | `code` | Cuándo | Campo del formulario |
|---|---|---|---|
| 403 | (sin código, el de hoy) | Falta `X-Qep-Client` | Ninguno |
| 429 | (sin cuerpo, el de hoy) | Política `credentials`: 10 por minuto por IP en esta ruta | Ninguno, aviso general |
| 401 | (el de hoy) | Sin sesión | Ninguno |
| 403 | `authorization.denied` | Sin `X-Tenant-Id`, header distinto de la ruta, tenant inexistente, inactivo o ajeno, o membresía no activa (suspendida, invitada, vencida, quitada) | Ninguno |
| 422 | `validation.failed`, con `errors` | `DisplayName` o `Slug` ausentes o vacíos; `TimeZone` de más de 100 o `Language` de más de 10 caracteres | `errors.DisplayName` → `displayName`; `errors.Slug` → `slug`; los otros dos, aviso general |
| 403 | `tenancy.workspace_creation.disabled` **(nuevo)** | El interruptor del tenant de origen está apagado | Ninguno; la SPA relee `/auth/me` y esconde la entrada |
| 422 | `tenancy.slug.invalid` | No son de 3 a 63 letras, dígitos o guiones | `slug` |
| 422 | `tenancy.slug.reserved` | Está en `TenantSlugReservations` | `slug` |
| 422 | `tenancy.settings.display_name.invalid` | No mide de 2 a 120 caracteres | `displayName` |
| 422 | `tenancy.settings.time_zone.invalid` | No es una zona IANA | Oculto en el formulario: aviso general |
| 422 | `tenancy.settings.language.invalid` | No es `es-419` ni `es-ES` | Oculto en el formulario: aviso general |
| 422 | `tenancy.slug.taken` | El slug es de otro, también si se pierde en la carrera | `slug` |
| 429 | `tenancy.workspace_creation.limit_reached` **(nuevo)**, con `Retry-After` | El tope de D-6 | Ninguno, aviso general |

**Nunca 404.** Un tenant ajeno y uno que no existe responden el mismo 403. Los códigos de dominio salen sin el mapa `errors`
(la SPA ya los mapea por código); el validador sólo cubre presencia y largo de los opcionales, para no tapar `slug.invalid`.

### 4.2 `GET /api/v1/auth/me` y todo lo que devuelve `SessionResponse`

`ActiveTenantResponse` suma `canCreateWorkspaces: bool`: el interruptor de ese tenant. La lista ya trae sólo membresías activas
en tenants activos (`MembershipRepository.ListActiveTenantSummariesByUserAsync`), así que no hace falta combinarlo con nada más.
Viaja acá, y el motivo se escribe en el DTO (regla BFF), porque el menú lo ve todo miembro y `cashier` no tiene
`tenancy.settings.read`. **Es una pista para dibujar el menú, no una autorización**, y no refleja el cupo de D-6.

Sale de `TenantRegionalSettings` (parámetro nuevo con default `false`), la consulta que `SessionEstablisher.cs:103` ya hace:
**cero consultas nuevas.**

### 4.3 Consola de operador (reemplaza a `/settings`; aprobada por el owner el 2026-12-02, por chat: «aprobado»)

- `POST /api/v1/tenants/{tenantId}/operator/tenants/{targetTenantId}/workspace-creation/changes` (nuevo), cuerpo
  `{ status: "active"|"inactive", reason, note|null }`. Mismo molde que `providers/changes`: permiso existente
  `operator.modules.manage` (política y `OperatorAuthorization`), candado del tenant destino, sin `If-Match`.
- **200** con `OperatorTenantDetailDto`. **404** `tenancy.tenant.not_found`. **422** `validation.failed` (con `errors`),
  `tenancy.workspace_creation.reason_not_allowed` y `tenancy.workspace_creation.no_changes` (nuevos, evaluados en ese orden). **403**
  `authorization.denied`. Los motivos por dirección son los de un proveedor: activar con `contract`, `courtesy` o `correction`;
  desactivar con `nonpayment`, `cancellation` o `correction`.
- `OperatorTenantDetailDto` suma **al final** `workspaceCreation: { status: "active"|"inactive", since, lastReason }`. `status` sale
  de la columna; `since` y `lastReason`, del último cambio en el historial, y son `null` si la consola nunca lo tocó.
- Historial: `kind: "workspaces"` con `moduleKey` y `providerKey` en `null`, y `fromStatus` y `toStatus` en
  `active`/`inactive`. `?module=` lo deja fuera, como a los proveedores.
- `GET` y `PUT /settings` y sus secciones **no cambian**: no muestran ni mueven el interruptor.

## 5. Interruptor: dónde vive, migración y rollout

- **Columna** `tenancy.tenants.allow_member_workspace_creation boolean NOT NULL DEFAULT false`; propiedad
  `Tenant.AllowMemberWorkspaceCreation`. No es un módulo: no se vende ni enmascara permisos.
- **No sube `Tenant.Version`**, como los módulos y los proveedores. La escritura es un `UPDATE` de esa sola columna por id, sin el
  token `Version`, dentro de la transacción del candado: un guardado simultáneo de `/settings` no la pisa (EF escribe sólo las
  columnas que cambió) ni recibe un 412 por ella, y al revés tampoco. No emite eventos, igual que suspender un tenant.
- **Migración 1 (`AddMemberWorkspaceCreation`), expand y aditiva:** un `AddColumn` con `defaultValue: false` y
  `HasDefaultValue(false)` en el modelo. Sin backfill ni tabla reescrita. No toca el `CHECK` de `tenant_modules`.
- **Migración 2 (`AddWorkspaceCreationChangeKind`), aditiva:** sólo amplía `CK_tenant_changes_kind` con `workspaces`, como
  `AddTenantProviders`. Acepta todo lo que escribe el código viejo; recrear el `CHECK` recorre la tabla, que es corta. El valor es
  `workspaces` y no `workspace_creation` porque la columna es `varchar(16)` y ese mide 18: así no se toca la columna. El `Down` no
  borra nada: si ya hay filas `workspaces`, falla (regla «una migración nunca borra datos», 2026-12-02).
- **Réplicas viejas en el rollout:** insertan tenants sin nombrar la columna (queda `false`), actualizan sólo las columnas que
  conocen, y responden 404 en las rutas nuevas y sin los campos nuevos. La SPA trata el campo ausente como `false`. Hoy hay una
  réplica con `RollingUpdate`, así que la ventana es de minutos.
- **Una réplica vieja lanza al leer un `kind` que no conoce** (`TenantChangeVocabulary.ParseKind`): el `GET …/history` sin
  `?module=` de un tenant con una fila `workspaces` da 500 ahí. El detalle no, porque filtra por `kind`. Se evita no
  moviendo el interruptor hasta terminar el rollout.
- **Rollback:** el código viejo ignora la columna y los workspaces ya creados son tenants normales, pero el historial de los
  tenants cuyo interruptor se movió da 500 hasta volver a subir o hasta borrar esas filas. La columna no se quita.

## 6. Creación

### 6.1 Flujo

Comando nuevo en `Modules.Tenancy.Application`, que usa un método nuevo de `ITenantRegistration`
(`RegisterMemberWorkspaceAsync`, con la forma de `RegisterInvitedTenantAsync`: guardar, confirmar, aprovisionar).
`RegisterOwnerTenantAsync` no cambia.

1. El endpoint compara el claim de tenant con la ruta y responde 403 si no coinciden o falta (§ 2.2, punto 4). El handler lo
   repite con `IExecutionContext`. Después, el validador.
2. `IUserDirectory.GetEmailAsync(subject)` (Tenancy ya referencia `Modules.Identity.Application`). Sin usuario: 403
   `authorization.denied`.
3. Abre `BeginUserLifecycleScopeAsync(email)`, que ya existe. Ese candado por persona sirve para tres cosas: serializa el doble
   clic y las dos pestañas, hace exacto el cupo de D-6, y evita que `OrphanUserCleanupWorker` borre al usuario entre la
   verificación y el `INSERT` (no hay FK entre esquemas).
4. **`DiscardPendingChanges()` y relectura** de la membresía y del tenant de origen. Es necesario: `MembershipDirectory` pudo
   cargar la membresía con seguimiento en el mismo scope al resolver permisos, y EF devolvería esa instancia vieja. Se exige
   tenant `Active`, membresía `Active` e interruptor encendido, **desde la base**, sin fiarse de la caché ni de la SPA.
5. Formato: `Tenant.EnsureValidRegistration`.
6. **Idempotencia.** Si el slug ya existe, y ese tenant está activo, es de una membresía del mismo usuario (`IsOwner`), tiene
   el mismo `DisplayName` y nació hace 10 minutos o menos, responde **201 con esos ids** sin escribir nada. Si no,
   `tenancy.slug.taken`. No revela nada: sólo confirma un tenant propio. No hay `Idempotency-Key`, porque exigiría cambiar el
   CORS y guardar llaves. La búsqueda usa `ITenantSlugDirectory`, que ya existe.
7. Cupo de D-6.
8. En un solo `SaveChangesAsync`: tenant, módulos (D-5), membresía `admin` activa y dueña (origen `registration`), las dos filas
   de auditoría y el outbox. Luego `CommitAsync`.
9. Aprovisionamiento de roles y compra mínima, después del commit (§ 6.4).

**Slug perdido en la carrera** contra otra persona: el candado es por usuario, no lo evita; lo decide `IX_tenants_slug`, que
`TenancyUnitOfWork` ya traduce a `422 tenancy.slug.taken`. La transacción se deshace entera: no queda tenant ni auditoría.

### 6.2 Módulos y origen

Con D-5, las filas de `tenant_modules` llevan `source = 'signup'`. No se agrega un origen nuevo: el `CHECK
CK_tenant_modules_source` es una lista cerrada y un valor nuevo sería otra migración sin ganancia. El origen real lo dice la
auditoría (§ 7).

### 6.3 Abuso

- **Intentos:** política existente `RateLimiterPolicies.Credentials` (por IP y por patrón de ruta, compartida en Valkey con
  `RateLimiting` prendida). Frena probar slugs en serie. En pruebas con `TestServer` la IP es `unknown` y el cupo se comparte:
  cada prueba cuida no pasar de 10 por minuto por host.
- **Creaciones:** cuenta, bajo el candado, los tenants con `created_at` en las últimas 24 horas cuyo `owner_membership_id` es una
  membresía del usuario. Incluye los de `/register`. Es un método de lectura nuevo en Tenancy; no necesita tabla, caché ni
  singleton, y vale igual con varias réplicas. Pasado el tope, `RequestRateLimitedException` (ya mapeada a 429 con `Retry-After`).
- El registro público sigue sin cupo: este tope no pretende cerrar esa puerta, sólo que ésta no sea más ancha.

### 6.4 Compensación

- **Antes del commit:** todo es una transacción de `TenancyDbContext`. No hay nada que compensar. Tampoco aplica el defecto del
  registro público (usuario aprovisionado sin membresía): acá el usuario ya existe y no se crea.
- **Después del commit:** el tenant es válido. `TenantRolesProvisioning` ya registra su fallo y el siguiente arranque siembra.
  En **este** camino, un fallo de `QuotationsNewTenantProvisioning` también se registra como `Error` con el id del tenant y se
  responde 201: devolver 500 invitaría a reintentar algo que ya existe. Efecto conocido: ese tenant queda con el mínimo por
  defecto de Quotations (6 unidades), editable en su configuración. El aprovisionamiento usa `CancellationToken.None`, para que
  cerrar la pestaña no lo deje a medias. No se borra el tenant.
- **Si se pierde la respuesta**, el reintento cae en la idempotencia (§ 6.1, paso 6). Pasados los 10 minutos da `slug.taken`, y
  el workspace ya sale en el selector.
- **Si el proceso muere entre el commit y el aprovisionamiento**, queda lo mismo que hoy en el signup: roles en el siguiente
  arranque y el mínimo por defecto.

## 7. Auditoría

Todo por `IAuditRecorder`, en la transacción del cambio. Acciones **nuevas**:

| Acción | `tenant_id` | Recurso | Actor | Cuándo |
|---|---|---|---|---|
| `tenancy.workspace_creation.enabled` / `.disabled` | el destino | `tenant` / el mismo | **el operador** | Al cambiarlo en la consola. `changed_fields` lleva `workspace_creation:<de>-><a>` y `reason:<motivo>`, como los proveedores |
| `tenancy.workspace.created` | **el de origen** | `tenant` / **el nuevo** | el miembro que lo creó | Además de la `tenancy.tenant.registered` del tenant nuevo, igual que hoy |

Con `tenancy.workspace.created` se responde «desde qué tenant y quién»: la fila une origen, nuevo y actor. El actor es el
`user_id`, como en el resto de la auditoría; la membresía es única por usuario y tenant, así que se deduce. Un reintento
idempotente y un cambio de la consola rechazado no escriben nada. Ninguna fila lleva nombre, slug ni correo. Los rechazos quedan en el registro
de fallas de request de siempre, no en auditoría.

El cambio de la consola deja además su fila en `tenancy.tenant_changes`, en la misma transacción.

## 8. Cachés, casos especiales y aislamiento

### 8.1 Que el tenant nuevo salga enseguida en `/auth/me`

- `/auth/me` **no está cacheado** en el backend: lee las membresías y los tenants de Postgres en cada llamada. Tras el commit, el
  siguiente `GET` trae el nuevo. La sesión guarda al usuario, no sus tenants: no se invalida ni se reemite.
- **Permisos:** la caché se indexa por `(usuario, tenant)`. El id se acuña en el request y nadie pudo consultarlo antes, así que no
  hay un «sin membresía» guardado. Aun así se llama `ITenantAccessVersion.BumpAsync(nuevo)` **antes y después** del guardado, por
  la regla de `infra-valkey-sesiones.md`; no lanza y cuesta casi nada.
- **El interruptor no altera permisos:** cambiarlo no exige `BumpAsync`. El `POST` lo lee de la base, así que apagarlo corta en el
  siguiente request en todas las réplicas. Una SPA abierta puede seguir mostrando la entrada hasta releer `/auth/me`; recibe el 403.
- **En la SPA:** `switchActiveTenant` ignora un id que no esté en la lista que le pasan
  (`qep-frontend/src/features/auth/hooks/use-active-tenant.ts:89`). Tiene que **releer `/auth/me` y sólo entonces** cambiar.

### 8.2 Membresía y sesión

- **Suspendida, quitada o vencida** en el origen: 403, aunque la caché de permisos siga tibia, por la relectura del paso 4. Entre
  esa lectura y el commit queda una ventana de milisegundos, porque suspender no toma este candado. Se acepta. **La misma ventana vale para el
  interruptor**, que la consola mueve con el candado del tenant y no con el de la persona: un alta que ya lo leyó encendido termina.
- **Suspender o quitar al miembro después** no toca su workspace: es su dueño allá. Su usuario no se borra por huérfano, porque
  conserva una membresía activa (`MembershipUserReferenceProbe`).
- **Suspender el tenant de origen** tampoco afecta a los que nacieron de él. No hay vínculo entre los dos, sólo auditoría.
- **Alguien sin ningún workspace** no puede usar esta ruta: no tiene origen. Sigue con `/register`.

### 8.3 Distribuidores, mayoristas y operador

- **No hay «tipo de tenant» en el agregado.** Un distribuidor es un tenant normal con una fila en Wholesale que lo apunta. No se
  hace excepción: con el interruptor apagado por defecto, es decisión del operador.
- El workspace nuevo **no queda vinculado a ningún mayorista** ni hereda los módulos acotados de una invitación. Como su creador es
  dueño, aparece entre los que puede vincular si **otra** invitación lo pide (`ListAdministeredActiveTenantsAsync`); es lo que ya
  pasa con uno registrado.
- **Tenant operador** (`Platform:OperatorTenantId`): tampoco hay excepción. Lo que se cree desde ahí es un tenant común, sin
  `operator.*`: ese permiso sólo sobrevive en el id configurado (`OperatorPermissionFilter`).
- **País:** siempre `CO`/`COP`, también desde un tenant español, porque el formulario no pide país y DO-4 prohíbe heredar. Se
  corrige en `/settings`, como hoy.
- **Términos:** `register-tenant` no registra aceptación (`ITermsAcceptances` sólo se usa en el alta de mayorista); esta ruta tampoco.

### 8.4 Stub de autenticación

- Con `Authentication:UseDevelopmentStub=true` el claim de tenant sale del header y **no prueba membresía**, y no se registra el
  middleware de CSRF (`Program.cs:319-322`). Por eso el handler relee la membresía y exige un usuario en Identity: un
  `X-Subject-Id` inventado recibe 403. Es a propósito; las pruebas con stub siembran usuario y membresía.
- `GET /auth/me` con el stub no mira la cookie: la prueba «sale enseguida» va con autenticación real.

### 8.5 Aislamiento

El cuerpo no lleva ids. El tenant nuevo se escribe sólo con su `TenantId` recién acuñado, y del origen se leen su estado, el
interruptor y la membresía propia. Ningún miembro, rol, cliente ni archivo cruza. La respuesta no dice nada del origen. La fila
`tenancy.workspace.created` sí le deja al tenant de origen el id del nuevo: es el requisito de auditoría, y un id no abre nada.

## 9. Qué NO cambia

`register-tenant`, `password/register-tenant`, `registration-policy` y la invitación de mayorista, con sus códigos;
`RegisterOwnerTenantAsync`; todo `/settings`, con sus secciones y sus etags; los permisos, roles y plantillas; los módulos por
defecto; la emisión y la caché de sesiones; CORS y CSRF; las demás operaciones de la consola de operador. Del
contrato viejo sólo se **agregan** campos.

**Arquitectura y permisos, para la revisión:**

- Permiso nuevo: **ninguno**. Política nueva: **ninguna**. Evento de outbox nuevo: **ninguno**.
- Referencias nuevas entre módulos: **ninguna**. `tests/ArchitectureTests/`: sin cambios previstos (ni singleton ni worker nuevos).
- Contrato HTTP: **cambia** (dos rutas; los campos `canCreateWorkspaces` y `workspaceCreation`; un `kind` de historial; cuatro
  códigos). Lo de la consola lo aprobó el owner el 2026-12-02 («aprobado»).
- Migraciones: **dos**, en `tenancy` (§ 5).
- `ITenantRegistration` gana un método; lo implementan también los dobles de `PasswordAuthApiTests` y `DistributorFakes`.

## 10. Pruebas (TDD: RED antes que GREEN)

**Unitarias, `Modules.Tenancy.UnitTests`**

- Agregado: nace en `false`. Vocabulario: `workspaces` ida y vuelta.
- Consola: permiso y doble capa (un no autorizado no toma el candado), 404, forma inválida, motivo por dirección, sin cambios en
  los dos sentidos, historial y auditoría con actor y motivo, candado primero y commit al final.
- Crear: interruptor apagado; cada estado de membresía que no es activa; tenant de origen inactivo; usuario sin correo; permisos
  vacíos con interruptor encendido **sí** crea; cupo en el límite y uno más; idempotencia con sus bordes (otro nombre, otro dueño,
  más de 10 minutos); el orden guardar, confirmar, aprovisionar; un aprovisionamiento que falla responde bien y se registra.

**Integración, `Modules.Tenancy.IntegrationTests`**

- Con autenticación real: encender, crear, `GET /auth/me` **en la misma sesión** trae el tenant nuevo con rol `admin`, y
  `/authorization/me` con el `X-Tenant-Id` nuevo responde 200. Un miembro de rol `advisor` también puede.
- 403 con: interruptor apagado, sin `X-Tenant-Id` (no 500), header distinto de la ruta, tenant ajeno e inexistente (mismo cuerpo),
  membresía suspendida por SQL **con la caché de permisos tibia**, tenant de origen inactivo con la caché tibia y fría, y sin
  `X-Qep-Client`.
- 422: cada código de § 4.1, y `errors` con `DisplayName` y `Slug`.
- Dos `POST` iguales a la vez: un solo tenant, los dos 201 con el mismo id. Dos usuarios con el mismo slug a la vez: un 201 y un
  422 `tenancy.slug.taken`, sin restos en `tenants`, `memberships` ni `audit.entries`. Dos `POST` distintos a la vez con el cupo en
  4 de 5: un 201 y un 429.
- Filas exactas de auditoría, con origen, nuevo y actor. Módulos con `GrantDefaultModulesOnSignup` en `true` y en `false`.
- El tenant de origen queda igual: misma versión, mismos miembros, módulos y roles.
- Consola: encender y apagar, el detalle y el historial (y fuera de `?module=`), auditoría, 422, no operador. Cambiar el
  interruptor y guardar `/settings` a la vez no pierde ninguna de las dos escrituras ni da 412, y no mueve `version`. El cambio se
  ve en el siguiente `/auth/me` y en el siguiente `POST …/workspaces`.
- Migraciones: una fila insertada sin la columna queda en `false`; el `CHECK` acepta el `kind` nuevo y rechaza otro; el `Down` de
  la segunda falla si hay filas `workspaces` y las conserva.
- `/auth/me`: `canCreateWorkspaces` por tenant, también para `cashier`; `RequestQueryBudgetTests` no sube.
- Regresión: `RegistrationApiTests`, `TenantSettingsSectionsApiTests`, `AuthSessionApiTests` y `PasswordAuthApiTests`.

**Arquitectura:** las de hoy, sin modificar. Si alguna obliga a tocarse, se para y se le pregunta al owner.

## 11. Orden de despliegue

1. **Backend primero.** La migración corre al arrancar; todo es aditivo y el interruptor está apagado, así que nadie ve nada.
2. **Comentar el contrato final** en <https://trello.com/c/v1QmJXwA> con el `Estado`.
3. **Frontend después:** la entrada en `UserMenu` si `canCreateWorkspaces` es `true` (ausente es `false`), el formulario de
   `/register`, el interruptor en la **consola de Plataforma** (no en `/settings`) con su `kind` en el historial, el mapeo de `tenancy.slug.reserved` y de los dos códigos nuevos, deshabilitar el botón
   mientras envía, y releer `/auth/me` antes de cambiar de workspace.
4. El operador lo enciende por tenant, **sólo cuando ya no quede ninguna réplica vieja** (§ 5). Si hay que retirarlo: se apaga el interruptor, o se devuelve el frontend y luego el backend.

Llevar `develop` a `main` lo hace el owner.

## 12. Lo que no se verificó

- No se corrieron builds ni pruebas (hay un gate en curso) ni se consultó ninguna base: el estado de producción sale sólo de
  `k8s/`.
- No se probó la app Android. Leído en su `develop`: `qepJson` usa `ignoreUnknownKeys = true`
  (`core/src/main/java/co/qcode/qepapp/core/network/ApiClient.kt:25`), así que el campo nuevo de `/auth/me` no debería afectarla.

Risk: medio. Abre una segunda vía de alta de tenants y toca `/auth/me`; lo acotan el interruptor apagado por defecto, la relectura de la membresía en la base, el cupo por persona y una migración aditiva.
