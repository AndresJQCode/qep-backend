# Registro de tenant: slug opcional y nombre del owner

Tarjeta: <https://trello.com/c/3IVIwqGp>. Rama: `feature/registro-slug-opcional`. Verificado contra `develop` en `540b9d716`.

## 1. Qué y por qué

Pedido, copia literal de la tarjeta:

> Título: [backend] Registro de tenant: slug opcional y nombre del owner
>
> Qué y por qué. Al crear un tenant se pide «Identificador» (slug), un dato que la persona no entiende, y no se pide su nombre: el owner nace sin `DisplayName` en la membresía. El owner (2026-12-08) quiere que el formulario pida sólo el nombre de la organización y el nombre de la persona, y que éste quede como nombre del miembro. Viene de https://trello.com/c/HjAsAnUM
>
> Estado: por construir. Verificado leyendo `qep-backend` `develop` (`540b9d716`).
>
> Para qué existe el slug (no se puede quitar): identificador único del tenant; va en las URL públicas de Soporte (`{BaseUrl}/{slug}`, consulta de ticket y encuesta: `GetFormSettings.cs`, `SupportOpeningSender.ConsultUrl`, `SupportSurveySender.cs`, `SupportPublicResolver.cs`) y en la consola de operador (lista, detalle y búsqueda). La tienda pública usa su propio slug. Por eso se genera solo, no se elimina.
>
> Contrato propuesto:
> - `POST /api/v1/auth/register-tenant` y `POST /api/v1/auth/password/register-tenant`:
>   - `slug`: pasa a opcional. Ausente o vacío: el backend lo genera con `ITenantSlugSuggestions.SuggestAsync(displayName)` (ya lo usa la aceptación de invitación mayorista), resolviendo la carrera de `tenancy.slug.taken` con otro candidato. Si llega, rigen las reglas y códigos de hoy.
>   - `ownerName`: string opcional (compatibilidad), recortado, máximo 150 (`Membership.DisplayNameMaxLength`). Se guarda como `DisplayName` de la membresía owner. Hoy `Membership.CreateActive` no lo recibe.
>   - Error: 422 `tenancy.membership.display_name_invalid` (existe en `Membership.cs`) si pasa el máximo; el frontend lo marca en el campo del nombre. Debe fallar antes de crear el usuario (estos endpoints no tienen compensación completa).
> - `POST /api/v1/tenants/{tenantId}/workspaces`:
>   - `slug` opcional con la misma regla (hoy el validador exige `NotEmpty`).
>   - El `DisplayName` del owner del workspace nuevo se copia de la membresía de origen (sin campo nuevo).
>   - Ojo: la repetición idempotente de 10 minutos (`IsSameRequestAsync`) hoy se apoya en el slug; sin slug hay que reconocer la repetición por persona + `displayName`, o un doble clic crea dos workspaces.
> - Lo que no cambia: respuestas, permisos, `tenancy.slug.*` cuando el slug viaja, el resto de campos.
>
> Requisitos: los tres altas aceptan el cuerpo sin `slug`; los dos registros públicos guardan `ownerName`.
>
> Decisiones pendientes del owner: ninguna que frene. Recomendación tomada: el slug generado no se muestra ni se edita en el alta; editarlo después no entra aquí.

`Prototipo:` no aplica: la tarjeta no trae prototipo y el cambio del backend no tiene pantalla propia (la pantalla es de
`qep-frontend`).
`Necesidad:` no aplica: la tarjeta no enlaza una necesidad de la skill `necesidad`; viene de la tarjeta
<https://trello.com/c/HjAsAnUM>.

### Criterios de aceptación

- **CA-1.** `POST /api/v1/auth/register-tenant` (Google) acepta el cuerpo sin `slug`, o con `slug` vacío o en blanco, y crea el
  tenant con un slug generado por `ITenantSlugSuggestions.SuggestAsync(displayName)`.
- **CA-2.** `POST /api/v1/auth/password/register-tenant` acepta lo mismo (hoy un `slug` nulo responde `422 tenancy.slug.invalid`).
- **CA-3.** `POST /api/v1/tenants/{tenantId}/workspaces` acepta lo mismo (hoy `422 validation.failed` con `errors.Slug`).
- **CA-4.** Si el slug generado lo toma otro alta entre la sugerencia y el guardado (`tenancy.slug.taken`), el alta reintenta con
  una sugerencia nueva; un slug que escribió la persona no se reemplaza nunca.
- **CA-5.** Con `slug` en el cuerpo rigen las reglas y los códigos de hoy (`tenancy.slug.invalid`, `.reserved`, `.taken`).
- **CA-6.** Los dos registros públicos guardan `ownerName` recortado como `DisplayName` de la membresía owner. Ausente, vacío o en
  blanco: la membresía nace sin nombre, como hoy.
- **CA-7.** `ownerName` de más de 150 caracteres (tras recortar) responde `422 tenancy.membership.display_name_invalid` **sin crear
  el usuario** en ninguno de los dos registros.
- **CA-8.** El owner del workspace nuevo nace con el `DisplayName` de su membresía en el tenant de origen (nulo si allá no tiene).
- **CA-9.** Sin slug, repetir el mismo pedido de workspace (misma persona, mismo `displayName`) dentro de los 10 minutos devuelve el
  workspace ya creado, sin escribir; dos pedidos iguales a la vez crean uno solo.
- **CA-10.** No cambian respuestas, permisos ni el resto de campos.

### Lo que la tarjeta afirma, verificado en el código

- Cierto: `Membership.CreateActive` no recibe nombre (`src/Modules/Tenancy/Modules.Tenancy.Domain/Membership.cs:208`);
  `Membership.DisplayNameMaxLength = 150` (línea 34); el código `tenancy.membership.display_name_invalid` existe
  (`NormalizeDisplayName`, línea 670).
- Cierto: `ITenantSlugSuggestions` existe (`src/Modules/Tenancy/Modules.Tenancy.Application/ITenantSlugSuggestions.cs`) y lo usa
  la aceptación mayorista con reintento en `WholesaleInvitationEndpoints.AcceptNewTenantAsync` (`SlugRetries = 3`).
- Cierto: el validador de workspaces exige `Slug` `NotEmpty` (`CreateMemberWorkspace.cs`, `CreateMemberWorkspaceValidator`) y
  la repetición idempotente se apoya en el slug (`TenantRegistrationService.IsSameRequestAsync`, buscado por
  `ITenantSlugDirectory.FindIdBySlugAsync`).
- **Matiz que la tarjeta no dice:** el registro con Google (`RegistrationEndpoints.RegisterAsync`) **no** valida nada antes de
  aprovisionar el usuario: el formato y el slug tomado se descubren en `RegisterOwnerTenantAsync`, ya con el usuario creado (el
  defecto conocido de `.claude/rules/tenancy-y-servicios.md`). El de contraseña sí valida antes
  (`EnsureRegistrableAsync`) y además borra el usuario si el paso del tenant falla. Para cumplir CA-7 en Google hay que validar
  antes de `ProvisionOwnerAsync` (ver § 2, «Validar antes de aprovisionar» y las desviaciones).
- **Matiz del respaldo de `TenantSlugs.Normalize`:** si el nombre deja menos de 3 caracteres ASCII útiles (p. ej. «Ñu»,
  «日本»), el slug sugerido es `distribuidor` (`TenantSlugs.Fallback`), una palabra pensada para la invitación mayorista. Se
  conserva (no se inventa otra); queda como decisión del owner que no frena (§ 8).

## 2. Diseño

Todo vive en el módulo **Tenancy** y en la raíz de composición **Api**. No hay migración: `tenancy.memberships.display_name`
ya existe y el slug sigue siendo obligatorio en la tabla.

### Dominio (`Modules.Tenancy.Domain`)

- **`Membership.CreateActive(..., string? displayName = null)`**: parámetro opcional al final. Nulo, vacío o en blanco deja
  `DisplayName` nulo (CA-6); si trae texto, pasa por `NormalizeDisplayName` (recorta, 1 a 150, si no
  `tenancy.membership.display_name_invalid`). El seeder (`TenancySeeder`) no cambia.
- **`Membership.EnsureValidOwnerDisplayName(string? displayName) : string?`**: estático público, la misma regla sin construir la
  membresía, para validar antes de aprovisionar al usuario. Imita a `Tenant.EnsureValidRegistration`, que existe por la misma
  razón. `CreateActive` lo usa por dentro, así la regla vive una sola vez.
- **`Tenant.EnsureValidRegistrationSettings(displayName, defaultCulture, timeZone, dateFormat, country, language)`**: se extrae de
  `Tenant.EnsureValidRegistration` la parte que no es el slug. `EnsureValidRegistration` queda como «slug + reservado +
  `EnsureValidRegistrationSettings`», con el mismo orden de códigos de hoy. Hace falta para validar un alta sin slug sin
  inventar uno de relleno.

### Aplicación (`Modules.Tenancy.Application`)

- **`TenantRegistrationData`** suma `string? OwnerName = null` (último, con nombre) y la propiedad calculada
  `bool GeneratesSlug => string.IsNullOrWhiteSpace(Slug)`. `Slug` sigue siendo `string`: vacío o en blanco significa «generarlo»
  (mismo criterio que `Language` en `ToRegistrationData`: el formulario puede mandar `""`).
- **`TenantRegistrationService`** recibe `ITenantSlugSuggestions` por constructor (ya registrado como scoped en
  `TenancyInfrastructureExtensions`).
  - `EnsureRegistrableAsync`: con slug, igual que hoy; sin slug, `Tenant.EnsureValidRegistrationSettings` y **no** consulta la
    disponibilidad. En los dos casos, después del formato del tenant y antes de tocar la base,
    `Membership.EnsureValidOwnerDisplayName(data.OwnerName)`.
  - `RegisterOwnerTenantAsync`: la membresía owner nace con `data.OwnerName`. Si `data.GeneratesSlug`, cada intento pide
    `SuggestAsync(data.DisplayName)`, arma tenant, módulos, membresía, auditoría y outbox, y guarda; si el guardado responde
    `TenantDomainException` `tenancy.slug.taken` y quedan intentos, `unitOfWork.DiscardPendingChanges()` y otra vuelta. Hasta
    `GeneratedSlugAttempts = 3` intentos; el último deja salir el 422. Con slug escrito no hay reintento (CA-4, CA-5). Se
    aprovisiona una sola vez, después del guardado que funcionó.
  - `RegisterMemberWorkspaceAsync`:
    - `EnsureCanCreateWorkspaceAsync` devuelve la membresía de origen que ya lee, y su `DisplayName` va al owner nuevo (CA-8).
    - Con slug: el camino de hoy, sin cambios (búsqueda por slug + `IsSameRequestAsync`).
    - Sin slug: `Tenant.EnsureValidRegistrationSettings`; luego la repetición por nombre,
      `ITenantWorkspaceCreation.FindRecentOwnedByNameAsync(userId, displayName.Trim(), now - WorkspaceRetryWindow)`; si
      encuentra uno, lo devuelve sin escribir (CA-9). Si no, `EnsureWithinDailyLimitAsync`, sugerencia, `AddOwnedTenant` y guardado
      con el mismo reintento por `tenancy.slug.taken`, todo bajo el candado de la persona.
    - El reintento dentro de la transacción del candado funciona porque EF Core crea un savepoint automático en `SaveChanges`
      cuando ya hay una transacción abierta y vuelve a él si falla; la prueba de integración de la carrera (paso 10.3) lo
      demuestra. Si no pasara, se para y se reporta: no se reemplaza por otro mecanismo sin decirlo.
  - `AddOwnedTenant` suma el parámetro `string? ownerDisplayName` y lo pasa a `Membership.CreateActive`. La invitación mayorista
    (`RegisterInvitedTenantAsync`) pasa `data.OwnerName`, que hoy siempre es nulo: no cambia.
- **`ITenantWorkspaceCreation.FindRecentOwnedByNameAsync(Guid userId, string displayName, DateTimeOffset since, CancellationToken)`
  `: Task<TenantId?>`**: el tenant `Active` más reciente cuyo owner es una membresía de esa persona, con ese `DisplayName` exacto
  y `CreatedAt >= since`. Mismo join que `ListOwnedCreationsSinceAsync` (owner sin FK: la membresía tiene que ser del mismo
  tenant). Se llama bajo el candado de la persona.
- **`CreateMemberWorkspaceValidator`**: se quita la regla de `Slug`. Las demás no cambian.

### Infraestructura (`Modules.Tenancy.Infrastructure`)

- **`TenantWorkspaceCreation.FindRecentOwnedByNameAsync`**: la consulta EF de arriba, `AsNoTracking`.

### Api (raíz de composición)

- **`RegisterTenantRequest`** y **`RegisterTenantWithPasswordRequest`**: `Slug` pasa a `string?` y se suma `string? OwnerName = null`
  al final. El JSON es `ownerName`.
- **`RegistrationEndpoints.ToRegistrationData`**: `slug` pasa a `string?` (nulo se guarda como `string.Empty`) y suma
  `string? ownerName = null`, con nombre. La aceptación mayorista y `MemberWorkspaceEndpoints` siguen compilando sin tocar sus
  argumentos.
- **Validar antes de aprovisionar (Google):** `RegisterAsync` llama `tenantRegistration.EnsureRegistrableAsync(data, ...)` después
  de leer el `sub` y antes de `ownerProvisioning.ProvisionOwnerAsync`, igual que ya lo hace el registro con contraseña. Arma `data`
  una sola vez y la reusa en `RegisterOwnerTenantAsync`.
- **Registro con contraseña:** se borra la guarda `request.Slug is null → tenancy.slug.invalid`; queda la de `DisplayName`. El
  orden documentado en el comentario de `RegisterTenantAsync` no cambia; se ajusta su texto (slug tomado sólo si viaja).
- **`CreateMemberWorkspaceRequest`**: sólo el comentario («los dos primeros son obligatorios» pasa a «sólo `DisplayName`»).

### Corrección de la revisión (2026-12-08)

- **El alta pública sin slug es idempotente.** Con slug escrito, el índice único frena el doble envío; generado, cada envío recibía
  otro y quedaban dos tenants. `RegisterOwnerTenantAsync` reutiliza el mecanismo del workspace cuando `GeneratesSlug`: candado de la
  persona (`BeginUserLifecycleScopeAsync`, con el correo que da `IUserDirectory`) y `FindRecentOwnedByNameAsync` en la misma ventana
  de 10 minutos. La repetición devuelve el tenant ya creado sin escribir ni aprovisionar. Con slug escrito no cambia nada. Con
  contraseña, la repetición además encola el aviso de cuenta existente, como todo registro con un email que ya existe.
- **Pendiente, fuera de este plan:** con Google, `OwnerProvisioningService` busca por email sin los vínculos y vuelve a insertar el
  de un owner ya vinculado (`IX_provider_links_provider_subject`, `500`). El código es el de `develop`. No deja tenants duplicados,
  pero la repetición no llega al tenant ya creado. El arreglo es de Identity (`ProviderLinkingService` ya consulta primero por
  proveedor).
- **La serie de slugs consecutivos tiene tope.** `TenantSlugSuggestions` llega hasta `-20` y después usa un número al azar de seis
  cifras: el registro público es anónimo y cada alta con un nombre repetido costaba una consulta más que la anterior. Mayorista usa
  la misma sugerencia: sólo cambia a partir del nombre número 21.
- Archivos que suma: `Modules.Tenancy.Infrastructure/Persistence/TenantSlugSuggestions.cs`,
  `Modules.Tenancy.Application/ITenantSlugSuggestions.cs` (documentación) y
  `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantSlugSuggestionsTests.cs`.

### Alternativas descartadas

- **Camino corto: generar el slug en el endpoint y reintentar ahí, como la aceptación mayorista.** Descartado: dejaría la regla
  de negocio en la Api y repetida en tres endpoints; el workspace pasa por el despachador y su reintento tiene que correr bajo el
  candado que toma el servicio. Mayorista lo hace en la Api porque cada intento necesitaba un scope nuevo; aquí
  `ITenancyUnitOfWork.DiscardPendingChanges` existe para eso, con precedente en `UpdateTenantSettingsSections`.
- **Mandar `ownerName` como parámetro aparte de `RegisterOwnerTenantAsync` y `EnsureRegistrableAsync`.** Descartado: cambiaría la
  firma de `ITenantRegistration` y de todos sus dobles; `TenantRegistrationData` ya es «lo que trae el formulario de alta».
- **Validar sólo `ownerName` antes de aprovisionar en Google** (sin `EnsureRegistrableAsync`). Descartado: el de contraseña ya usa
  `EnsureRegistrableAsync` para lo mismo, y dejarlo fuera mantiene vivo el usuario huérfano por slug tomado o formato inválido.
- **Validador de FluentValidation para `ownerName` en los registros públicos.** Descartado: los registros no pasan por el
  despachador ni tienen validador, y su 422 llega como código de dominio que el frontend mapea a campo
  (`DOMAIN_CODE_FIELDS`); la tarjeta pide justo ese código.
- **Reconocer la repetición del workspace sin slug por el slug sugerido.** Descartado: la sugerencia del segundo pedido es otra
  (`mi-tienda-2`), así que el doble clic crearía dos workspaces.
- **Tomar el nombre del owner del claim `name` de Google.** No se pide en la tarjeta: no se inventa.

### Desviaciones del contrato propuesto

- **D-1. Google valida antes de aprovisionar.** Un cuerpo inválido (formato, slug escrito tomado, `ownerName` largo) responde 422
  antes de mirar el correo; con correo sin verificar y cuerpo inválido, antes salía 403 y ahora sale 422. Con cuerpo válido, igual
  que hoy. Motivo: CA-7 exige fallar antes de crear el usuario, y de paso un slug tomado deja de dejar un usuario sin membresía.
- **D-2. Slug en blanco cuenta como ausente** (`"   "` genera), no como `tenancy.slug.invalid`. Motivo: la tarjeta dice «ausente o
  vacío», y es el criterio de `Language` en el mismo `ToRegistrationData`.
- **D-3. Sin slug, la repetición del workspace es «misma persona + mismo `displayName` recortado» en 10 minutos.** Una persona que
  crea a propósito dos workspaces con el mismo nombre en 10 minutos recibe el primero. Es lo que pide la tarjeta; se escribe en el
  README.

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
| --- | --- |
| `Membership.EnsureValidOwnerDisplayName` | `src/Modules/Tenancy/Modules.Tenancy.Domain/Tenant.cs` (`EnsureValidRegistration`) |
| `Membership.CreateActive(displayName)` | `src/Modules/Tenancy/Modules.Tenancy.Domain/Membership.cs` (`Invite`, que ya normaliza el nombre) |
| `Tenant.EnsureValidRegistrationSettings` | `src/Modules/Tenancy/Modules.Tenancy.Domain/Tenant.cs` (`EnsureValidRegistration`) |
| Reintento con `DiscardPendingChanges` | `src/Modules/Tenancy/Modules.Tenancy.Application/UpdateTenantSettingsSections.cs` (bucle con `MaxAttempts`) |
| Reintento sólo con slug generado | `src/Api/WholesaleInvitationEndpoints.cs` (`AcceptNewTenantAsync`, filtro `requestedSlug is null`) |
| `FindRecentOwnedByNameAsync` | `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenantWorkspaceCreation.cs` (`ListOwnedCreationsSinceAsync`) |
| Doble de sugerencias en unitarias | `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/WorkspaceCreationTestDoubles.cs` (`InMemoryTenants`) |
| Doble de UoW que choca en el guardado | `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/WorkspaceCreationTestDoubles.cs` (`LifecycleUnitOfWork`) |
| Carrera de sugerencias en integración | `tests/Modules/Wholesale/Modules.Wholesale.IntegrationTests/InvitationAcceptanceApiTests.cs` (`SlugRace`) |
| Prueba de «no crea el usuario» | `tests/Modules/Identity/Modules.Identity.IntegrationTests/PasswordAuthApiTests.cs` (`RegisterWithANullSlugOrDisplayNameReturns422AndCreatesNoUser`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (por eso se conserva `TenantSlugs.Fallback`); el `Up` no
  borra datos (no hay migración).
- `CLAUDE.md` § Convenciones: APIs como BFF (el slug lo resuelve el backend para que la pantalla no lo pida); ningún status se
  arma a mano en un handler (`ApiExceptionHandler` mapea `TenantDomainException` → 422); traducir errores de base va en
  Infrastructure (el `tenancy.slug.taken` ya lo traduce `TenancyUnitOfWork` por el índice `IX_tenants_slug`; Application sólo lo
  atrapa por código).
- `CLAUDE.md` § Convenciones, «Un caso de uso con texto libre lleva validador»: no se aplica a los registros públicos por la
  excepción documentada en el `CLAUDE.md` del workspace («`register-tenant` no tiene validador… su 422 llega como código de
  dominio»). El workspace conserva su validador.
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición, nunca con `Set-Content`; rutas absolutas del worktree.
- `.claude/rules/tenancy-y-servicios.md`: el defecto conocido del registro sin compensación (este cambio lo achica para el caso
  de cuerpo inválido, no lo cierra); el aprovisionamiento corre después del commit y no es atómico.
- `.claude/rules/pruebas-y-entorno-local.md`: lógica nueva en `*.UnitTests`; host con Postgres sólo para lo que toca base o HTTP;
  `$env:Seed__Enabled = "false"` en esta máquina; una prueba que reemplaza servicios (`SlugRace`) levanta su propio host;
  **al cambiar un campo de requerido a opcional, barrer los cuerpos crudos** que esperaban el 422 viejo
  (`PasswordAuthApiTests`, `MemberWorkspaceApiTests.EachInvalidBodyAnswersItsCode`, `CreateMemberWorkspaceHandlerTests`).
- `CLAUDE.md` del workspace, presupuesto de pruebas: integración filtrada por nombre mientras se itera; el gate lo corre quien
  cierra la rama.

## 5. Archivos

Producción:

- `src/Modules/Tenancy/Modules.Tenancy.Domain/Membership.cs`: `CreateActive` con `displayName` opcional y
  `EnsureValidOwnerDisplayName`.
- `src/Modules/Tenancy/Modules.Tenancy.Domain/Tenant.cs`: extraer `EnsureValidRegistrationSettings`.
- `src/Modules/Tenancy/Modules.Tenancy.Application/ITenantRegistration.cs`: `TenantRegistrationData.OwnerName` y
  `GeneratesSlug`; documentación de `EnsureRegistrableAsync` (sin slug no mira disponibilidad; valida `OwnerName`).
- `src/Modules/Tenancy/Modules.Tenancy.Application/TenantRegistrationService.cs`: sugerencia, reintento, nombre del owner,
  repetición por nombre.
- `src/Modules/Tenancy/Modules.Tenancy.Application/ITenantWorkspaceCreation.cs`: `FindRecentOwnedByNameAsync`.
- `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenantWorkspaceCreation.cs`: su consulta.
- `src/Modules/Tenancy/Modules.Tenancy.Application/CreateMemberWorkspace.cs`: el validador sin `Slug` y su comentario.
- `src/Api/RegistrationEndpoints.cs`: `RegisterTenantRequest`, `ToRegistrationData`, validar antes de aprovisionar.
- `src/Api/PasswordAuthEndpoints.cs`: `RegisterTenantWithPasswordRequest`, sin la guarda del slug nulo, `ownerName`.
- `src/Api/MemberWorkspaceEndpoints.cs`: sólo el comentario de `CreateMemberWorkspaceRequest`.
- `README.md`: § «Crear un workspace desde la sesión» (cuerpo, repetición sin slug, fila de `validation.failed`), la línea del
  owner que «entra por `register-tenant` sin nombre» (§ perfil de membresía) y una fila para `slug`/`ownerName` de los registros.

Pruebas:

- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/MembershipTests.cs`: nombre del owner en `CreateActive` y
  `EnsureValidOwnerDisplayName`.
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantTests.cs`: `EnsureValidRegistrationSettings`.
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantRegistrationServiceTests.cs`: registro público sin slug, reintento,
  nombre del owner, `EnsureRegistrableAsync`; constructor con el doble nuevo.
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/MemberWorkspaceRegistrationTests.cs`: workspace sin slug, repetición por nombre,
  nombre copiado, reintento.
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/WorkspaceCreationTestDoubles.cs`: `FakeWorkspaceCreation` implementa la
  consulta nueva; dobles nuevos `FakeSlugSuggestions` y `SlugCollidingUnitOfWork` (o equivalentes, § 8).
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/CreateMemberWorkspaceHandlerTests.cs`: `Slug` deja de ser error de validación.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/WorkspaceCreationPersistenceTests.cs`: la consulta nueva contra Postgres.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/RegistrationApiTests.cs`: Google sin slug, `ownerName`, 422 sin usuario,
  carrera del slug generado.
- `tests/Modules/Identity/Modules.Identity.IntegrationTests/PasswordAuthApiTests.cs`: contraseña sin slug, `ownerName`, 422 sin
  usuario; el caso `null` slug de la teoría cambia.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/MemberWorkspaceApiTests.cs`: workspace sin slug, nombre copiado, doble
  pedido igual a la vez; `EachInvalidBodyAnswersItsCode` sin `Slug`.

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por paso (o por par de pasos encadenados). RED antes que GREEN, con la
salida literal. Si el RED es de compilación, la evidencia es la salida del build.

### Bloque A: dominio y registro público en Application (unitarias)

**Paso 1. Nombre del owner en la membresía (CA-6, CA-7).** En `MembershipTests`, primero:

- `CreateActiveStoresTheOwnerNameTrimmed`: `CreateActive(..., displayName: "  Ana Pérez ")` → `DisplayName == "Ana Pérez"`.
- `CreateActiveWithoutNameOrBlankLeavesItUnnamed` (`[Theory]` con `null`, `""`, `"   "`) → `DisplayName` nulo.
- `CreateActiveRejectsANameLongerThan150`: 151 caracteres → `TenantDomainException` `tenancy.membership.display_name_invalid`;
  150 exactos pasa.
- `EnsureValidOwnerDisplayNameReturnsTheTrimmedNameOrNull`: `" Ana "` → `"Ana"`, `"  "` → `null`, 151 → el mismo código.

Cambio: `public static string? EnsureValidOwnerDisplayName(string? displayName)` (blanco → `null`, si no `NormalizeDisplayName`) y
`CreateActive(MembershipId id, Guid userId, TenantId tenantId, IEnumerable<string> roles, string origin, DateTimeOffset createdAt,
string? displayName = null)` que asigna `DisplayName = EnsureValidOwnerDisplayName(displayName)` en el inicializador.

**Paso 2. Validar el tenant sin slug.** En `TenantTests`, primero:

- `EnsureValidRegistrationSettingsThrowsTheSameCodesWithoutASlug` (`[Theory]`): `"M"` → `tenancy.settings.display_name.invalid`;
  zona `"Marte/Olimpo"` → `tenancy.settings.time_zone.invalid`; `language: "en-US"` → `tenancy.settings.language.invalid`.
- `EnsureValidRegistrationSettingsAcceptsAValidForm`: no lanza.

Cambio: `public static void EnsureValidRegistrationSettings(string displayName, string defaultCulture, string timeZone, string
dateFormat, string? country = null, string? language = null)`, y `EnsureValidRegistration` la llama después de `ValidateSlug` y
`EnsureNotReserved`. `EnsureValidRegistrationThrowsTheSameCodesAsCreate` sigue verde sin tocarla.

**Paso 3. `EnsureRegistrableAsync` sin slug y con `OwnerName` (CA-2, CA-7).** En `TenantRegistrationServiceTests`, primero:

- `EnsureRegistrableWithoutSlugDoesNotAskForTheSlug`: `Data with { Slug = "" }` con `RecordingSlugAvailability` → no lanza y la
  disponibilidad no se consultó.
- `EnsureRegistrableWithoutSlugStillValidatesTheForm`: `Slug = ""`, `DisplayName = "M"` → `tenancy.settings.display_name.invalid`.
- `EnsureRegistrableRejectsATooLongOwnerNameBeforeAskingForTheSlug`: `OwnerName` de 151 → `tenancy.membership.display_name_invalid`
  y la disponibilidad no se consultó.

Cambio: `TenantRegistrationData` con `string? OwnerName = null` y `public bool GeneratesSlug => string.IsNullOrWhiteSpace(Slug);`;
`EnsureRegistrableAsync` según § 2. El constructor de `TenantRegistrationService` suma `ITenantSlugSuggestions slugSuggestions`
(colocación a criterio, § 8); se actualizan las construcciones de los tests con `FakeSlugSuggestions`.

**Paso 4. Registro público sin slug y con nombre (CA-1, CA-2, CA-6).** Primero:

- `SignupWithoutSlugUsesTheSuggestionForTheName`: `Data with { Slug = "", DisplayName = "Ferretería Central" }` y
  `FakeSlugSuggestions` que conoce `ferreteria-central` como tomado → el tenant guardado tiene slug `ferreteria-central-2`
  (literal, no calculado con `TenantSlugs`).
- `SignupStoresTheOwnerNameInTheOwnerMembership`: `OwnerName = " Ana Pérez "` → la membresía añadida tiene
  `DisplayName == "Ana Pérez"`.
- `SignupWithoutOwnerNameLeavesTheOwnerUnnamed`.
- `SignupWithAWrittenSlugDoesNotAskForASuggestion`: el doble de sugerencias no se llamó.

Cambio: `RegisterOwnerTenantAsync` resuelve el slug y pasa `data.OwnerName` a `Membership.CreateActive`.

**Paso 5. Reintento del slug generado (CA-4).** Primero, con `SlugCollidingUnitOfWork(collisions: n)` que lanza
`TenantDomainException("tenancy.slug.taken", ...)` en los `n` primeros `SaveChangesAsync` y anota `discard`:

- `SignupWithAGeneratedSlugRetriesWithANewSuggestionWhenTheSaveLosesIt` (`n = 1`): un solo tenant guardado (el del segundo
  intento), una entrada de auditoría `tenancy.tenant.registered`, un `MembershipAcceptedDomainEvent` en el outbox, un `discard`, y
  el aprovisionamiento corrió una vez.
- `SignupWithAGeneratedSlugGivesUpAfterThreeAttempts` (`n = 3`): sale `tenancy.slug.taken` y no se aprovisionó.
- `SignupWithAWrittenSlugDoesNotRetry` (`n = 1`, slug escrito): sale `tenancy.slug.taken` al primer guardado, sin `discard`.

Cambio: el bucle de `GeneratedSlugAttempts = 3` en `RegisterOwnerTenantAsync` (§ 2). Los dobles en memoria tienen que soltar lo
añadido al `discard` para que la afirmación de «un solo tenant» tenga sentido (§ 8).

Al cerrar el bloque: `dotnet test tests/Modules/Tenancy/Modules.Tenancy.UnitTests` completo y revisión del bloque.

### Bloque B: workspace (unitarias + una de persistencia)

**Paso 6. La consulta de la repetición por nombre (CA-9).** En `WorkspaceCreationPersistenceTests`, primero
`FindRecentOwnedByNameReturnsOnlyAnActiveTenantOfThatPersonWithThatNameAfterTheCut`: siembra, para la persona, un tenant
«Mi Tienda» de hace 5 min (esperado), uno «Mi Tienda» de hace 11 min, uno «Otra» de hace 1 min, uno «Mi Tienda» suspendido, y uno
«Mi Tienda» de otra persona; con `since = now - 10 min` devuelve el primero, y con otro nombre devuelve `null`. Mismo estilo de
siembra que `TheOwnedCreationsAreThoseOfThatPersonAfterTheCut`.

Cambio: `Task<TenantId?> FindRecentOwnedByNameAsync(Guid userId, string displayName, DateTimeOffset since, CancellationToken
cancellationToken)` en el puerto, su consulta en `TenantWorkspaceCreation`, y `FakeWorkspaceCreation` con una lista
`Recent` de `(TenantId, string DisplayName, DateTimeOffset CreatedAt)` que filtra igual.

**Paso 7. El validador no exige slug (CA-3).** En `CreateMemberWorkspaceHandlerTests`, primero:

- `MissingOrTooLongFieldsAreValidationErrorsWithTheirField` pasa a esperar `["DisplayName", "Language", "TimeZone"]`.
- `AnEmptySlugIsNotAValidationError`: `Data with { Slug = string.Empty }` llega a `RecordingRegistration`.

Cambio: borrar `RuleFor(command => command.Data.Slug)` y ajustar el comentario del validador.

**Paso 8. Workspace sin slug, nombre copiado y repetición (CA-3, CA-8, CA-9).** En `MemberWorkspaceRegistrationTests`, primero:

- `AWorkspaceWithoutSlugGetsTheSuggestionForItsName`: `Data with { Slug = "" }` → tenant con slug `mi-tienda` (o `mi-tienda-2` si
  el doble lo conoce tomado).
- `TheOwnerOfTheNewWorkspaceCarriesTheNameOfTheOriginMembership`: la membresía de origen con `DisplayName` «Ana Origen» → la del
  owner nuevo tiene «Ana Origen»; con origen sin nombre, nulo.
- `ARepeatedRequestWithoutSlugReturnsTheWorkspaceItAlreadyCreated`: `FakeWorkspaceCreation.Recent` con un tenant de la persona
  «Mi Tienda» de hace 10 min y el cupo lleno → devuelve ese id y `AssertNothingWritten()`.
- `ARequestWithoutSlugAndAnotherNameIsANewWorkspace`: lo reciente es «Otra» → crea.
- `AGeneratedSlugLostInTheSaveIsRetriedUnderTheSameLock`: `SlugCollidingUnitOfWork` con candado (`n = 1`) → un tenant, un
  `lock`, un `commit`, y las dos entradas de auditoría (`tenancy.tenant.registered` y `tenancy.workspace.created`) una sola vez.
- `TheFormatWithoutSlugFailsBeforeLookingForARepetition`: `Slug = ""`, `DisplayName = "M"` →
  `tenancy.settings.display_name.invalid` y `AssertNothingWritten()`.

Cambio: `RegisterMemberWorkspaceAsync`, `EnsureCanCreateWorkspaceAsync` (devuelve `Membership`) y `AddOwnedTenant(...,
string? ownerDisplayName)` según § 2. `ARepeatedRequestReturnsTheWorkspaceItAlreadyCreated` y `ASlugThatIsNotTheSameRequestIsTaken`
(con slug) siguen verdes sin tocarse.

Al cerrar el bloque: unitarias de Tenancy completas, `WorkspaceCreationPersistenceTests` y revisión del bloque.

### Bloque C: Api, integración y README

**Paso 9. Registro con Google (CA-1, CA-5, CA-6, CA-7).** En `RegistrationApiTests`, primero (host propio, como las vecinas):

- `RegisterWithoutSlugGeneratesItFromTheNameAndStoresTheOwnerName`: cuerpo `{ displayName: "Ferretería Central", ownerName:
  " Ana Pérez " }` → 201; `tenancy.tenants.slug = 'ferreteria-central'`; `tenancy.memberships.display_name = 'Ana Pérez'` para la
  membresía owner. Un segundo registro de otra persona con el mismo nombre y `slug: ""` → `ferreteria-central-2`.
- `RegisterWithATooLongOwnerNameIs422AndCreatesNoUser`: `ownerName` de 151 → 422 `tenancy.membership.display_name_invalid` y
  `SELECT count(*) FROM identity.users WHERE email = @email` = 0.
- `RegisterWithATakenWrittenSlugCreatesNoUser`: amplía el caso de `RegisterTenantRejectsASlugAlreadyTaken`: la segunda persona no
  queda en `identity.users` (D-1).

Cambio: `RegisterTenantRequest`, `ToRegistrationData` y `EnsureRegistrableAsync` antes de `ProvisionOwnerAsync` (§ 2).

**Paso 10. Registro con contraseña, carrera y workspace (CA-2, CA-3, CA-4, CA-8, CA-9).**

1. `PasswordAuthApiTests`: la teoría `RegisterWithANullSlugOrDisplayNameReturns422AndCreatesNoUser` pierde el caso `null` slug (su
   comportamiento cambió, se renombra a `RegisterWithANullDisplayNameReturns422AndCreatesNoUser`); nuevas
   `RegisterWithoutSlugCreatesTheTenantWithAGeneratedSlugAndTheOwnerName` (202, slug derivado del nombre, `display_name` guardado)
   y `RegisterWithATooLongOwnerNameReturns422AndCreatesNoUser` (cuenta de usuarios 0). Cambio: el request, sin la guarda del slug
   nulo, `ownerName` en `ToRegistrationData`.
2. `RegistrationApiTests.TwoRegistrationsRacingForTheSameGeneratedSlugBothSucceed`: con un doble tipo `SlugRace` (las dos
   primeras sugerencias devuelven la misma) instalado con `WithWebHostBuilder`/`ConfigureTestServices`, dos registros a la vez con
   el mismo nombre → los dos 201, slugs distintos, dos tenants. Host propio (reemplaza un servicio).
3. `MemberWorkspaceApiTests`:
   - `EachInvalidBodyAnswersItsCode`: `errors` de `{}` pasa a `["DisplayName"]`.
   - `AWorkspaceWithoutSlugGetsOneFromItsNameAndTheOwnerKeepsTheOriginName`: la persona de origen registrada con `ownerName`
     (ampliar `MemberWorkspaceApiHarness.RegisterAsync` con un `ownerName` opcional) → 201, slug derivado, `display_name` del
     owner nuevo igual al de origen.
   - `TwoEqualRequestsWithoutSlugAtOnceCreateOneWorkspace`: como `TwoEqualRequestsAtOnceCreateOneWorkspace`, sin `slug`.
   - `TwoPeopleRacingForTheSameGeneratedSlugBothGetAWorkspace`: con el doble `SlugRace`, dos personas, mismo nombre, sin slug →
     las dos 201, slugs distintos. Es la prueba del savepoint dentro del candado (§ 2).

**Paso 11. README.** Sin prueba (documentación): § «Crear un workspace desde la sesión» (cuerpo `{ displayName, slug?, timeZone?,
language? }`, la repetición sin slug por nombre (D-3), la fila de `validation.failed` sin `errors.Slug`), una fila de
`slug`/`ownerName` para los dos registros y la frase del owner que «entra por `register-tenant` sin nombre».

Al cerrar el bloque: las clases de integración tocadas, una vez cada una, filtradas por clase al final del bloque, en fila (nunca
dos a la vez); revisión del bloque. El gate (`.\scripts\test-feature.ps1`) lo corre quien cierra la rama.

Cobertura: CA-1 (4, 9), CA-2 (3, 4, 10.1), CA-3 (7, 8, 10.3), CA-4 (5, 8, 10.2, 10.3), CA-5 (4, 5, 9), CA-6 (1, 4, 9, 10.1),
CA-7 (1, 3, 9, 10.1), CA-8 (8, 10.3), CA-9 (6, 8, 10.3), CA-10 (las pruebas existentes de respuestas y permisos siguen verdes sin
tocarse).

## 7. Atajos prohibidos

- Generar el slug o reintentar en los endpoints (Api) en vez de en `TenantRegistrationService`.
- Copiar la regla del nombre (recortar, 150) en el endpoint o en el servicio en vez de usar `Membership.EnsureValidOwnerDisplayName`.
- Validar `ownerName` después de `ProvisionOwnerAsync` en Google y «arreglarlo» borrando el usuario: la tarjeta pide fallar antes.
- Pasar un slug de relleno a `Tenant.EnsureValidRegistration` para validar el resto, en vez de `EnsureValidRegistrationSettings`.
- Reintentar también cuando la persona escribió el slug, o tragarse `tenancy.slug.taken` tras el último intento.
- Reconocer la repetición del workspace sin slug por el slug sugerido, o quitarla («el límite de 5 al día ya lo cubre»).
- Atrapar `DbUpdateException`/`PostgresException` en Application: el código de dominio ya lo traduce `TenancyUnitOfWork`.
- Cambiar `TenantSlugs.Fallback` o la regla de `Normalize` (los usa Mayorista y tienen sus pruebas).
- Pruebas tautológicas: el slug esperado va como literal (`ferreteria-central-2`), no calculado con `TenantSlugs.WithSuffix`.
- Mockear `Membership` o `Tenant` en las unitarias: se usan los reales; sólo puertos (repositorios, UoW, sugerencias, reloj) tienen
  doble, como en las pruebas vecinas.
- Borrar el caso viejo de la teoría de `PasswordAuthApiTests` sin reemplazar lo que afirmaba por la prueba del comportamiento nuevo.

## 8. Lo que queda al criterio del implementador

- Dónde va `ITenantSlugSuggestions` en el constructor de `TenantRegistrationService` y cómo se llaman los dobles nuevos
  (`FakeSlugSuggestions`, `SlugCollidingUnitOfWork`), y si se extienden los existentes en vez de crear otros.
- La forma del bucle de reintento (método privado genérico o bucle en cada alta), siempre con `GeneratedSlugAttempts = 3`.
- Cómo hacen los dobles en memoria para soltar lo añadido al `discard` (p. ej. el doble de UoW recibe las listas a vaciar).
- Hacer `ValidateDisplayName` tolerante a nulo (`value?.Trim() ?? string.Empty`) si una prueba nueva lo necesita; hoy un
  `displayName` nulo en el registro con Google da 500 (preexistente, fuera de alcance si no se toca).
- El texto exacto de los comentarios y del README.

**Decisión del owner que no frena:** el respaldo `distribuidor` de `TenantSlugs.Fallback` aparecerá en tenants cuyo nombre no deja
3 caracteres ASCII útiles. Se conserva hasta que el owner decida otro; cambiarlo afecta a Mayorista.

**Para `qep-frontend`** (lo crea quien cierra la rama): quitar el campo «Identificador» del alta y del workspace, pedir
`ownerName` en los dos registros públicos y mapear `tenancy.membership.display_name_invalid` al campo del nombre.
