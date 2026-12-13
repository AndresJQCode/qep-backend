# Claves de API: techo de privilegios en los scopes — diseño

Fecha: 2026-12-13. Rama: `feature/api-key-scope-ceiling` (base `develop` fdcc1345e). Repo: `qep-backend`.
Tarjeta: <https://trello.com/c/oa9z2qEN>. Origen: pendiente R-2 de <https://trello.com/c/gVKFHBu7> (merge `318313b19`,
spec [`2026-12-11-fine-grained-permissions-design.md`](2026-12-11-fine-grained-permissions-design.md)).
Decisión del owner, 2026-12-13: opción A.

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> Qué pasa (verificado en el código): `CreateApiKeyHandler` (src/Modules/ApiAccess/Modules.ApiAccess.Application/CreateApiKey.cs)
> exige sólo `apikey.manage` y valida que cada scope exista y esté disponible para el tenant (`ApiScopeCatalog.AvailableForAsync`). No
> compara los scopes con los permisos de quien crea la clave: con `apikey.manage` se puede crear una clave con scopes (p. ej. de
> plantillas) que esa persona no podría usar en la consola. Escalada de privilegios.
> Decisión: opción A
> - Cada `ApiScopeDefinition` declara el permiso (o permisos) de consola que equivale. El mapa se arma con lo que existe en
>   `<Modulo>Permissions`; un scope sin equivalente claro se marca en el spec como decisión pendiente, no se inventa.
> - `CreateApiKeyHandler` aplica `PrivilegeCeiling.EnsureWithin` (o la misma regla) sobre esos permisos: 403
>   `authorization.role.exceeds_own_permissions`.
> - `GET /api-keys/scopes` (`ListApiScopesHandler`) suma `grantable` por scope, con el mismo patrón del catálogo de roles, para que la
>   pantalla no ofrezca lo que la API rechaza (BFF: el motivo va en el DTO).
> - Claves ya creadas: no se tocan (registrarlo en el cierre).
> - Crear la tarjeta [frontend] para deshabilitar los scopes con `grantable: false` y mostrar el 403 (la crea la sesión, no tú).
> Descartadas: B (`apikey.manage` sólo para admin), C (documentarlo como deseado).

**Lo que dice el código (verificado; gana sobre la tarjeta):**

- El permiso se llama `developer.api_key.manage` (`ApiAccessPermissions.ApiKeyManage`); la tarjeta lo abrevia `apikey.manage`. De
  fábrica sólo lo tiene `admin` (`CompositionRootTests.TheApiKeyPermissionRequiresTheDeveloperModuleAndGoesOnlyToAdmin`), pero un rol
  custom puede llevarlo sin los de mensajería: ese es el caso que se cierra.
- `CreateApiKeyHandler.HandleAsync` (`CreateApiKey.cs:68-141`): autoriza con `ApiAccessAuthorization.EnsureAsync(... ApiKeyManage)`,
  valida, busca la membresía, mira el tope de 25 claves y comprueba que cada scope esté en `scopeCatalog.AvailableForAsync`. No mira los
  permisos de quien crea.
- **Es el único camino que concede scopes.** `ApiKeyEndpoints` expone sólo `GET /`, `GET /scopes`, `GET /requests`, `POST /` y
  `POST /{id}/revoke`; el agregado `ApiKey` asigna `Scopes` sólo en `Create` (`ApiKey.cs:37`) y no tiene editar ni rotar. Ningún otro
  código de `src/` construye `CreateApiKeyCommand` ni llama `ApiKey.Create`.
- `ApiScopeDefinition` vive en `BuildingBlocks.Application/ApiAccessContracts.cs` (record posicional: `Key`, `Name`, `Description`,
  `Category`, `RequiredModule`, `RestrictableByConnection`). Hay **un solo scope registrado**: `MessagingScopes.TemplatesSend`
  (`whatsapp.templates.send`), en `MessagingRegistration.AddMessagingModuleApiScopes` (`src/Bootstrapper/Registration/MessagingRegistration.cs:356-366`).
- **Equivalente de consola de `whatsapp.templates.send` (claro, sin decisión pendiente).** El scope abre las cuatro rutas de
  `ExternalWhatsAppEndpoints` (`GET /connections`, `GET /connections/{id}/templates`, `POST /messages`, `GET /messages/{id}`). Sus
  gemelas de la consola en `MessagingEndpoints.cs` piden: `GET /connections` y `GET /connections/{id}/templates` →
  `MessagingPermissions.ConversationRead` (líneas 63-69); enviar plantilla `POST /conversations/{id}/messages/template` y abrir
  conversación `POST /conversations` → `MessagingPermissions.ConversationManage` (líneas 74-84; `OutboundGuards.cs:42,81` lo revalida).
  `TemplateManage` **no** aplica: es crear y aprovisionar plantillas, que la clave no hace. Mapa: `[messaging.conversation.read,
  messaging.conversation.manage]`.
- `PrivilegeCeiling` (`src/Modules/Tenancy/Modules.Tenancy.Application/PrivilegeCeiling.cs`) mide contra los claims de quien pide
  (`IExecutionContext.HasPermission`), que ya son sus permisos efectivos. `Modules.ApiAccess.Application` ya referencia
  `Modules.Tenancy.Application` (`CreateApiKey.cs:6`, `ApiScopeCatalog.cs:2`): **no hay referencia nueva entre módulos**.
- Los dos permisos son de núcleo (`RequiredModules: []`, `OfferedWith = [messaging]`, `MessagingRegistration.cs:225-246`): la máscara
  de módulos no los quita del claim, así que el techo no depende de si `messaging` está prendido (eso ya lo filtra `AvailableForAsync`).
- **Roles y stub.** `admin` lleva `ConversationRead` y `ConversationManage` (`AuthorizationRegistration.cs:194-195`) y es el único rol
  de fábrica con `ApiKeyManage`: un admin sigue creando la clave como hoy. `advisor` también los lleva (líneas 371-372), pero no tiene
  `ApiKeyManage`. El stub de desarrollo sin `X-Permissions` concede sólo permisos de tenancy (`DevelopmentAuthenticationHandler.cs:85-95`),
  que no incluyen `ApiKeyManage`: no podía crear claves antes y sigue igual. **No se cambia el default del stub**
  (`.claude/rules/tenancy-y-servicios.md`).
- `GET /scopes` devuelve `ApiScopeDto(Key, Name, Description, RestrictableByConnection)` (`ApiAccessDtos.cs:35`) sin `grantable`.

**Criterios de aceptación:**

- **CA-1.** Cada `ApiScopeDefinition` declara los permisos de consola que equivale (`ConsolePermissions`), no vacío y con permisos que
  existen en el catálogo. `whatsapp.templates.send` declara exactamente `messaging.conversation.read` y `messaging.conversation.manage`.
- **CA-2.** `POST /api/v1/tenants/{tenantId}/api-keys` con un scope cuyos permisos de consola no tiene quien crea responde
  `403 authorization.role.exceeds_own_permissions`, sin crear la clave ni auditar `api_access.key.created` (`ApiKeyAuditActions.Created`).
- **CA-3.** Quien tiene `developer.api_key.manage` y todos los permisos de consola de los scopes pedidos crea la clave (201), como hoy.
  `admin` tiene los permisos de consola de todos los scopes registrados.
- **CA-4.** `GET /api/v1/tenants/{tenantId}/api-keys/scopes` suma `grantable` por scope: `true` si quien pregunta tiene todos sus
  permisos de consola, `false` si no, con la misma regla de CA-2 (`PrivilegeCeiling.IsWithin`). El motivo va en el DTO.
- **CA-5.** Las claves ya creadas no se tocan: sin migración, sin cambio en `ApiKeyVerifier` ni en la autenticación por clave; una clave
  sembrada antes sigue autenticando.
- **CA-6.** La tarjeta `[frontend]` (deshabilitar scopes con `grantable: false` y mostrar el 403) la crea la sesión que cierra la rama,
  con el contrato de la sección 2. Este spec no la crea.

Prototipo: ninguno.
Necesidad: ninguno.
Evidencia: API

## 2. Diseño

| Pieza | Capa / módulo | Patrón del repo |
|---|---|---|
| `ApiScopeDefinition.ConsolePermissions` (`IReadOnlyList<string>`, último parámetro posicional, obligatorio) | BuildingBlocks.Application | Contrato que cada módulo registra en DI; como `PermissionDefinition.RequiredModules`/`OfferedWith`, se declara junto al registro |
| Mapa de `whatsapp.templates.send` | Bootstrapper, `MessagingRegistration.AddMessagingModuleApiScopes` | Composition root: Bootstrapper ve `MessagingPermissions`; BuildingBlocks y ApiAccess no |
| Techo al crear | ApiAccess.Application, `CreateApiKeyHandler` | `PrivilegeCeiling.EnsureWithin` después de comprobar que los scopes existen, como `CreateRoleHandler` (`RoleCommands.cs:150-154`) |
| `grantable` en el catálogo de scopes | ApiAccess.Application, `ListApiScopesHandler` + `ApiScopeDto` | `PrivilegeCeiling.IsWithin`, como `AuthorizationCatalogEndpoints.GetCatalogAsync` (`grantable` de roles y permisos) |
| Amarre del mapa | `tests/ArchitectureTests/.../CompositionRootTests.cs` | Como `EveryApiScopeDeclaresARealModule` |

**Contrato resultante (para la tarjeta `[frontend]`):**

- `GET /api/v1/tenants/{tenantId}/api-keys/scopes` → `200`, `{ categories: [ { category, scopes: [ { key, name, description,
  restrictableByConnection, grantable } ] } ] }`. Campo nuevo, aditivo: `grantable: boolean`.
- `POST /api/v1/tenants/{tenantId}/api-keys` → nuevo `403` con `code: "authorization.role.exceeds_own_permissions"` (problem details del
  `ApiExceptionHandler`, vía `RequestForbiddenException`). Orden de errores: `403 authorization.denied`/política → `422 validation.failed`
  (campos) → `422 api_access.key_limit_reached` (tope) → `422 validation.failed` `scopes` (módulo apagado) → **`403
  authorization.role.exceeds_own_permissions`** → `422` `connectionIds` / `403 external.connection_not_allowed`.

**Por qué el techo va después del 422 de scopes y no antes de validar.** La regla del handler es «autorizar antes de validar» para que
quien tiene el permiso en otro tenant no reciba el mapa de errores; eso ya lo cubre `ApiAccessAuthorization.EnsureAsync` al inicio. El
techo necesita saber qué permisos equivale cada scope, y eso sólo existe para un scope conocido y disponible: es la misma posición que
en `CreateRoleHandler` (después de `EnsureKnownPermissions`).

**Por qué `ConsolePermissions` es obligatorio y no opcional con `[]` por defecto.** Con `[]`, `PrivilegeCeiling.IsWithin` da `true`: un
scope nuevo que olvide el mapa quedaría sin techo, en silencio. Obligatorio, no compila sin declararlo; la prueba de composición
rechaza además la lista vacía.

**Alternativas descartadas:**

- **B (`apikey.manage` sólo para admin) y C (documentarlo como deseado):** descartadas por el owner en la tarjeta.
- **Camino corto: comparar en el handler contra una lista fija de permisos de mensajería.** Acopla ApiAccess a Messaging (no lo ve) y un
  scope nuevo quedaría sin techo; el mapa tiene que vivir en la definición que registra cada módulo.
- **Mapa en un diccionario aparte en ApiAccess (scope → permisos):** dos fuentes de verdad para un mismo scope; un scope registrado sin
  entrada en el diccionario pasaría sin techo.
- **Copiar la regla (`granted.All(context.HasPermission)`) en el handler:** la regla dice «vive en `PrivilegeCeiling`; no la copies en
  un handler» (`.claude/rules/tenancy-y-servicios.md`).
- **Revisar las claves ya creadas (revocar las que exceden):** fuera de la decisión del owner («no se tocan»).

## 3. Código a imitar

- `ConsolePermissions` en el contrato y su declaración en el registro: `PermissionDefinition` con `RequiredModules`/`OfferedWith`
  (`src/Modules/Authorization/Modules.Authorization.Application/RoleCatalog.cs`, registrado en
  `src/Bootstrapper/Registration/MessagingRegistration.cs:225-246`).
- Techo en un comando que concede: `CreateRoleHandler.HandleAsync`
  (`src/Modules/Authorization/Modules.Authorization.Application/RoleCommands.cs:146-154`).
- `grantable` en un catálogo: `AuthorizationCatalogEndpoints.GetCatalogAsync` y el comentario del campo en
  `PermissionCatalogItemResponse` (`src/Api/AuthorizationCatalogEndpoints.cs:139-143, 211-213`).
- Prueba de integración del 403 con evidencia: `PrivilegeCeilingApiTests.InvitingWithARoleThatGrantsAPermissionTheInviterLacksIs403`
  (`tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/PrivilegeCeilingApiTests.cs:42-70`).
- Prueba de integración de `grantable`: `AuthorizationCatalogApiTests.TheCatalogMarksWhatTheCallerCanGrant`
  (`tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/AuthorizationCatalogApiTests.cs:234-…`).
- Arranque y cliente de las pruebas del módulo: `ApiKeyAdminApiTests.OpenAsync` y `ApiAccessApiHarness.CreateClient`
  (`tests/Modules/ApiAccess/Modules.ApiAccess.IntegrationTests/`).
- Amarre de composición de scopes: `CompositionRootTests.EveryApiScopeDeclaresARealModule` y `FactoryPermissions`
  (`tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs:2463-2490`).

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones: «Las APIs se construyen como backend for frontend … el motivo se escribe en el DTO» (`grantable`);
  «Aislamiento de tenant, doble capa … Devuelve 403, nunca 404»; «Ningún status HTTP se arma a mano en un handler»
  (`RequestForbiddenException` → `ApiExceptionHandler`).
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; «No inventar» (el mapa sale de las rutas de la consola, sección 1);
  commits con `Session:` y `Co-Authored-By:`; sin migración (no aplica la regla del `Up`).
- `CLAUDE.md` «Specs, planes y contratos no piden aprobación»: el contrato nuevo (`grantable`, 403) y la prueba modificada en
  `tests/ArchitectureTests/` se nombran en el comentario de cierre; no bloquean.
- `.claude/rules/tenancy-y-servicios.md`: «Techo de privilegios … La regla vive en `PrivilegeCeiling` … no la copies en un handler.
  Una prueba que concede declara sus permisos en `X-Permissions` (`StubPermissions.Admin`); no se cambia el default del stub» y «La API
  externa no usa `IExecutionContext` sino `IApiCaller` … una clave nunca recibe claims `permission` … Un scope nuevo se registra con
  `ApiScopeDefinition` en DI».
- `.claude/rules/pruebas-y-entorno-local.md`: «El stub de desarrollo concede sólo los permisos de tenancy por defecto. Una prueba que
  necesita un permiso de otro módulo tiene que pedirlo por `X-Permissions`» (por eso las pruebas que crean claves suman los dos permisos
  de mensajería).
- `.claude/rules/messaging.md` (se carga por `src/Bootstrapper/**/Messaging*.cs`): no trae regla sobre scopes; sólo se toca el registro
  del scope.
- `.claude/rules/sql-entre-modulos.md` (se carga por `src/Bootstrapper/**`): no aplica, no hay SQL entre módulos.
- `.claude/rules/tenancy-y-servicios.md` y `CLAUDE.md` § Verificación / Ejecución por bloques: integración filtrada por nombre mientras
  se itera; el gate (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra, no el implementador.
- `docs/glosario.md`: **Empresa** (`Tenant`). Los demás términos (clave de API, scope, techo de privilegios) no están en el glosario; se
  usan con su nombre en el código (`ApiKey`, `ApiScopeDefinition`, `PrivilegeCeiling`).

## 5. Archivos

Producción:

- `src/BuildingBlocks/BuildingBlocks.Application/ApiAccessContracts.cs` — modificar: `ApiScopeDefinition` gana `IReadOnlyList<string>
  ConsolePermissions` (último posicional) y su doc.
- `src/Bootstrapper/Registration/MessagingRegistration.cs` — modificar: `whatsapp.templates.send` declara
  `[MessagingPermissions.ConversationRead, MessagingPermissions.ConversationManage]` con comentario del porqué.
- `src/Modules/ApiAccess/Modules.ApiAccess.Application/CreateApiKey.cs` — modificar: `PrivilegeCeiling.EnsureWithin` sobre los
  `ConsolePermissions` de los scopes pedidos.
- `src/Modules/ApiAccess/Modules.ApiAccess.Application/ListApiScopes.cs` — modificar: calcula `grantable` con
  `PrivilegeCeiling.IsWithin`.
- `src/Modules/ApiAccess/Modules.ApiAccess.Application/ApiAccessDtos.cs` — modificar: `ApiScopeDto` gana `bool Grantable` (último) con
  el comentario BFF.

Pruebas:

- `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` — tres pruebas nuevas del mapa (paso 1).
- `tests/Modules/ApiAccess/Modules.ApiAccess.UnitTests/CreateApiKeyValidatorTests.cs` — compilar: el `ApiScopeDefinition` de la prueba
  suma `ConsolePermissions`.
- `tests/Modules/ApiAccess/Modules.ApiAccess.IntegrationTests/ApiKeyAdminApiTests.cs` — cuatro pruebas nuevas (pasos 2-3) y ajuste del
  cliente `admin` de `OpenAsync` y del catálogo de `UseCatalogWithoutRestrictableScopes`.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ExternalApiEndToEndTests.cs` — el cliente `admin` de `ArrangeAsync` suma
  `MessagingPermissions.ConversationRead` y `ConversationManage` (crea claves por HTTP).
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/ServerErrorDetailApiTests.cs` — el cliente `admin` suma los mismos dos
  permisos, para que el 500 que prueba no dependa de que el techo vaya después del tope de claves.

Evidencia (la dejan las pruebas en `TestResults/evidencia/` con `ApiEvidence.WriteAsync`):

- `ApiKey_crear_scope_que_excede_403.json`
- `ApiKey_scopes_grantable_false.json`

No se tocan: migraciones, `ApiKeyVerifier`, `ApiKey` (dominio), `docs/estado.md` (se actualiza en `develop` al mergear),
`TenantDeletionApiTests` (crea la clave con `StubPermissions.Admin`, que ya trae los dos permisos).

## 6. Pasos

Un bloque, un implementador; cada paso es un commit. RED de compilación con la salida del build; integración filtrada por nombre
(`--filter "FullyQualifiedName~<Prueba>"`) con `-e DOCKER_HOST=npipe://./pipe/kiri`, nunca la clase completa ni el gate.

**Paso 1 — El contrato y el mapa (CA-1, CA-3 en su mitad de roles).**

1. RED (compilación): en `CompositionRootTests.cs`, junto a `TheTemplatesSendScopeIsRestrictableAndBelongsToMessaging`:
   - `EveryApiScopeDeclaresRegisteredConsolePermissions`: para cada `RegisteredApiScopes()`, `Assert.NotEmpty(scope.ConsolePermissions)`;
     cada permiso está en `RegisteredPermissionDefinitions().Select(p => p.Permission)`; ninguno cumple
     `OperatorPermissionFilter.IsOperatorPermission` (un admin de una empresa normal no lo tendría); sin repetidos.
   - `TheTemplatesSendScopeEquatesToReadingAndAnsweringTheInbox`: el scope `MessagingScopes.TemplatesSend` tiene
     `scope.ConsolePermissions.Order(StringComparer.Ordinal)` igual a los literales
     `["messaging.conversation.manage", "messaging.conversation.read"]`.
   - `AdminHoldsTheConsolePermissionsOfEveryApiScope`: con `BuildPlatformServices().BuildServiceProvider()`, cada permiso de consola de
     cada scope está en `FactoryPermissions(provider, "admin")` (quien tiene de fábrica `developer.api_key.manage` puede conceder todo
     scope).
   Evidencia RED: `dotnet build tests/ArchitectureTests/ArchitectureTests` falla con `CS1061` (`ApiScopeDefinition` no tiene
   `ConsolePermissions`).
2. GREEN:
   - `ApiAccessContracts.cs`:
     ```csharp
     public sealed record ApiScopeDefinition(
         string Key,
         string Name,
         string Description,
         string Category,
         string RequiredModule,
         bool RestrictableByConnection,
         IReadOnlyList<string> ConsolePermissions);
     ```
     Doc del parámetro: los permisos de consola que hacen lo mismo que el scope; quien crea la clave tiene que tenerlos todos (techo de
     privilegios, spec 2026-12-13). Texto porque BuildingBlocks no ve los `<Modulo>Permissions`; la prueba de composición lo amarra al
     catálogo.
   - `MessagingRegistration.AddMessagingModuleApiScopes`: suma
     `ConsolePermissions: [MessagingPermissions.ConversationRead, MessagingPermissions.ConversationManage]` con el comentario: «Spec
     2026-12-13: en la consola, listar números y plantillas pide `ConversationRead` y enviar una plantilla o abrir una conversación pide
     `ConversationManage`. `TemplateManage` no: la clave no crea ni aprovisiona plantillas.»
   - Compilar lo que construye el record: `CreateApiKeyValidatorTests.TemplatesSend` y `ApiKeyAdminApiTests.UseCatalogWithoutRestrictableScopes`
     suman `ConsolePermissions: ["messaging.conversation.read", "messaging.conversation.manage"]`.
   - Correr `dotnet test tests/ArchitectureTests/ArchitectureTests --filter "FullyQualifiedName~ApiScope"` y
     `dotnet test tests/Modules/ApiAccess/Modules.ApiAccess.UnitTests`: verdes.
   Commit: `feat(api-access): declare the console permissions each API scope equates to`.

**Paso 2 — El techo al crear (CA-2, CA-3).**

En `ApiKeyAdminApiTests.cs`: constantes privadas `ConversationRead = "messaging.conversation.read"` y
`ConversationManage = "messaging.conversation.manage"`; `OpenAsync` crea `admin` con
`ApiAccessPermissions.ApiKeyManage, ConversationRead, ConversationManage` (sin esto las pruebas que ya crean claves darían 403).

1. RED (integración, filtrada):
   - `CreatingAKeyWithAScopeBeyondTheCreatorsPermissionsIs403` (Fact): `OpenAsync()`; cliente `reader` =
     `CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ApiKeyManage, ConversationRead)` (le falta `ConversationManage`);
     `HttpRequestMessage(Post, Route(tenantId))` con cuerpo `new { name = "ERP", scopes = new[] { TemplatesSend }, connectionIds =
     (Guid[]?)null, expiresAt = (DateTimeOffset?)null }`. Afirma: `403` y `code == "authorization.role.exceeds_own_permissions"`
     (`AssertProblemAsync`); `SELECT count(*) FROM api_access.api_keys WHERE tenant_id = @tenantId` = 0;
     `AuditCountAsync(..., ApiKeyAuditActions.Created)` = 0. Deja
     `ApiEvidence.WriteAsync("ApiKey_crear_scope_que_excede_403.json", request, body, response)`.
   - `CreatingAKeyIs403WhenTheCreatorLacksAnyEquivalentPermission` (Theory, sin evidencia): `[InlineData(new string[0])]` (sólo
     `ApiKeyManage`) e `[InlineData(new[] { "messaging.conversation.manage" })]` (sin `ConversationRead`); el cliente lleva
     `ApiKeyManage` más los de la fila. Afirma `403 authorization.role.exceeds_own_permissions` y 0 filas en `api_access.api_keys`.
   - `ACreatorWithTheEquivalentPermissionsCreatesTheKey` (Fact): el `admin` de `OpenAsync` (los tres permisos) crea `"ERP"` → `201` y
     la clave trae el scope `TemplatesSend`. (Hoy pasa; queda como guarda de CA-3 junto a las existentes.)
   Evidencia RED: las dos primeras dan `201` en vez de `403`.
2. GREEN en `CreateApiKeyHandler.HandleAsync`, justo después del `throw Invalid("scopes", ...)` de disponibilidad y antes del bloque
   de `ConnectionIds`:
   ```csharp
   // Spec 2026-12-13 (techo de privilegios): una clave no puede hacer lo que quien la crea no podría hacer en la consola.
   // Va después de saber que los scopes existen y están disponibles: sólo así se sabe a qué permisos equivalen.
   PrivilegeCeiling.EnsureWithin(executionContext, scopes.SelectMany(scope => available[scope].ConsolePermissions));
   ```
   En `ExternalApiEndToEndTests.ArrangeAsync` y `ServerErrorDetailApiTests`, el cliente `admin` suma
   `MessagingPermissions.ConversationRead, MessagingPermissions.ConversationManage`.
   Correr filtrado: `--filter "FullyQualifiedName~CreatingAKey|FullyQualifiedName~ACreatorWithTheEquivalentPermissions|FullyQualifiedName~CreateReturnsTheSecretOnlyInThe201"`
   en `Modules.ApiAccess.IntegrationTests`, y `--filter "FullyQualifiedName~TheSecretNeverAppearsInLogsAuditOrRequestFailures|FullyQualifiedName~AnUnexpectedFailureAnswersAFixedDetail"`
   en `Modules.Messaging.IntegrationTests`. Al cierre del bloque, la clase `ApiKeyAdminApiTests` completa una vez.
   Commit: `fix(api-access): cap API key scopes at the creator's console permissions`.

**Paso 3 — `grantable` en el catálogo de scopes (CA-4).**

1. RED (compilación + integración): `TheScopeCatalogMarksWhatTheCallerCanGrant` (Fact) en `ApiKeyAdminApiTests`: `OpenAsync()`
   (messaging prendido). Con `admin` (tres permisos), `GET Route(tenantId, "/scopes")` → el scope `TemplatesSend` trae
   `grantable == true`. Con `reader` (`ApiKeyManage, ConversationRead`), `HttpRequestMessage(Get, Route(tenantId, "/scopes"))` → `200`,
   el scope sigue listado (no se oculta) con `grantable == false` y `restrictableByConnection == true`. Deja
   `ApiEvidence.WriteAsync("ApiKey_scopes_grantable_false.json", request, null, response)`.
   Evidencia RED: `GetProperty("grantable")` lanza `KeyNotFoundException` (el campo no existe).
2. GREEN:
   - `ApiAccessDtos.cs`:
     ```csharp
     /// <summary><c>Grantable</c> (spec 2026-12-13): false si quien pregunta no tiene todos los permisos de consola del scope. La
     /// pantalla lo muestra deshabilitado en vez de ofrecer lo que la API rechaza con 403
     /// <c>authorization.role.exceeds_own_permissions</c>; sin el campo tendría que conocer el mapa scope → permisos, que vive en el
     /// backend. Se lista igual, para que se entienda por qué no se puede marcar.</summary>
     public sealed record ApiScopeDto(string Key, string Name, string Description, bool RestrictableByConnection, bool Grantable);
     ```
   - `ListApiScopesHandler`: `new ApiScopeDto(definition.Key, definition.Name, definition.Description,
     definition.RestrictableByConnection, PrivilegeCeiling.IsWithin(executionContext, definition.ConsolePermissions))`.
   Correr filtrado `--filter "FullyQualifiedName~TheScopeCatalog|FullyQualifiedName~ScopeCatalogOnlyListsScopesOfEnabledModules"`.
   Commit: `feat(api-access): mark which API scopes the caller can grant`.

**Paso 4 — Las claves ya creadas no cambian (CA-5) y cierre del bloque (CA-6).**

- Sin prueba nueva: CA-5 lo prueba que no haya cambio en `ApiKeyVerifier`, en el dominio ni migración (`git diff --stat develop...HEAD`
  sin `Migrations/`), y que sigan en verde las pruebas que siembran la clave por SQL y autentican con ella. Correr filtrado
  `--filter "FullyQualifiedName~ExternalApiAuthTests"` en `Modules.Messaging.IntegrationTests`.
- `dotnet build src/Api` limpio y `git status --short` también en el checkout principal (que siga limpio).
- El reporte del implementador lista, para el comentario de cierre: contrato nuevo (`grantable`, 403), prueba modificada en
  `tests/ArchitectureTests/` (aviso «Requiere autorización del owner» del gate, informativo), claves existentes intactas, y que la
  tarjeta `[frontend]` (CA-6) queda para la sesión que cierra, con el contrato de la sección 2.

## 7. Atajos prohibidos

- Copiar `granted.All(context.HasPermission)` en el handler en vez de llamar `PrivilegeCeiling`.
- Lista fija de permisos de mensajería en ApiAccess, o un diccionario scope → permisos fuera de `ApiScopeDefinition`.
- `ConsolePermissions` opcional o con `[]` por defecto (un scope sin mapa quedaría sin techo).
- Ocultar los scopes no concedibles de `GET /scopes` en vez de marcarlos con `grantable: false`.
- Cambiar el default del stub de desarrollo para que las pruebas pasen; se declara `X-Permissions`.
- Armar el 403 a mano (`Results.Forbid`, `Results.Problem`) en vez de `RequestForbiddenException` vía `PrivilegeCeiling`.
- Migración o tarea que revoque o recorte claves existentes.
- Evidencia tomada a mano (curl, captura): sólo la que dejan las pruebas con `ApiEvidence.WriteAsync`.
- Datos reales en una captura o un `.json`: sólo datos de seed del harness (tenant registrado por la prueba, nombre «ERP»).
- Una evidencia del `201` de crear: trae el secreto de la clave; las evidencias de esta tarjeta son el 403 y el catálogo.
- Correr la clase completa mientras se itera, o el gate.

## 8. Lo que queda al criterio del implementador

- La redacción exacta de los comentarios y del doc de `ConsolePermissions`, en español colombiano con tuteo, conservando el motivo.
- Si las dos variantes de la Theory del paso 2 se expresan con `InlineData` o `MemberData`.
- El helper local de las pruebas para leer el scope del catálogo (`categories[0].scopes[0]` o búsqueda por `key`), siempre por la
  respuesta HTTP.
