# Editor de roles: el catálogo sólo ofrece permisos de las capacidades que el tenant tiene

Tarjeta: <https://trello.com/c/bjYqBWyZ> — `[backend] Editor de roles: el catálogo ofrece permisos de módulos que el tenant no
tiene` (clase compleja). Rama: `feature/catalogo-roles-modulos`.

## 1. Qué y por qué

Al editar un rol, un tenant sin el módulo de agentes IA (o sin bandeja, embudo, chatbots o copiloto) ve y puede marcar permisos de
esas capacidades. `GET /api/v1/tenants/{tenantId}/authorization/catalog` filtra con `ModuleEntitlementMask`, pero esos permisos
se registran con `RequiredModules: []` (núcleo) a propósito, para que con la capacidad apagada el 403 salga
`tenancy.module_not_enabled` y no `authorization.denied`. El efecto lateral es que el catálogo los ofrece siempre.

Criterios de aceptación:

1. Con la capacidad apagada (no efectiva) para el tenant, `permissions[]` del catálogo no trae sus permisos: `ai.agent.*` sin
   `ai`; `ai.copilot.*` sin `copilot`; `automations.chatbot.*` sin `automations`; los ocho `messaging.*` sin `messaging`; los tres
   de `pipeline.*` sin `pipeline`.
2. Con la capacidad prendida, el catálogo los trae como hoy.
3. `roles[].permissions` tampoco los trae, y `roles[].assignable` sale del mismo cálculo: un rol (de fábrica o custom) que sólo
   concede permisos de una capacidad apagada sale `assignable: false`, y agregarlo a una invitación o a un miembro responde
   `422 tenancy.membership.role_unavailable`, como Cajero sin `pos`. Asesor sigue `assignable: true` sin `messaging` ni
   `pipeline` (concede permisos de núcleo).
4. No cambia la autorización: los claims efectivos (`/authorization/me`, cookie y stub) y los 403 con su código
   (`tenancy.module_not_enabled`) quedan como hoy.
5. No cambia lo guardado: `GET /authorization/roles` devuelve los permisos del rol aunque la capacidad esté apagada, y guardar un rol
   con esos permisos sigue aceptado (`RoleWriteRules.EnsureKnownPermissions`), para que el rol recupere lo suyo si el módulo vuelve.
6. Los permisos de núcleo de plataforma (Tenancy, Storage, Platform, Operator e Integrations) se siguen ofreciendo siempre.
7. Misma ruta, mismo permiso (`advisorship.read`), misma forma de respuesta y mismo `catalogVersion`.

Prototipo: no aplica (cambio de backend sin pantalla nueva; el editor del frontend ya pinta sólo lo que trae el catálogo).

Necesidad: <https://trello.com/c/EfiCIw99>

Pedido de la tarjeta, copia literal:

> Qué y por qué. Al editar un rol (p. ej. Cajero o Gestor de agenda), un tenant sin el módulo de agentes IA puede asignarle
> permisos de agentes IA. El editor sólo debe ofrecer permisos de módulos que el tenant tiene. Viene de
> https://trello.com/c/EfiCIw99
> Causa (verificada leyendo develop 540b9d716, no reproducida): GET /api/v1/tenants/{tenantId}/authorization/catalog filtra
> permissions con ModuleEntitlementMask (src/Api/AuthorizationCatalogEndpoints.cs), pero los permisos de Messaging, Pipeline,
> Automations y Ai (agentes y copiloto) se registran con RequiredModules: [] (src/Bootstrapper/QepServiceCollectionExtensions.cs,
> ~4740-4925). Son núcleo a propósito: así el 403 con el módulo apagado sale tenancy.module_not_enabled y no authorization.denied.
> Efecto lateral: el catálogo los ofrece siempre.
> Contrato propuesto:
> - Misma ruta, mismo permiso (advisorship.read), misma forma de respuesta.
> - permissions[] y roles[].permissions dejan de incluir los permisos cuya capacidad está apagada para el tenant: ai.agent.* →
>   módulo ai; ai.copilot.* → copilot; automations.* → automations; los de Mensajería → messaging; los de Embudo → pipeline.
> - Recomendación: declarar en PermissionDefinition el módulo «con el que se ofrece», separado de RequiredModules, para no cambiar
>   la autorización ni los códigos de error. Revisar también RoleAssignability/assignable y RoleReferenceValidator, que usan el
>   mismo cálculo, y los permisos de núcleo de Integrations (esos sí deben seguir).
> - No cambia: los permisos guardados en los roles (/authorization/roles) y la validación al guardar, para que el rol recupere lo
>   suyo si el módulo vuelve.
> Requisitos: con el módulo apagado, el catálogo no trae esos permisos. El frontend no necesita cambios: arma el editor sólo con lo
> que trae el catálogo y conserva al guardar lo que no muestra.
> Decisiones pendientes del owner: ninguna.

## 2. Diseño

### Qué hay hoy (verificado en el código, rama sobre `develop` 540b9d716)

- `GetCatalogAsync` (`src/Api/AuthorizationCatalogEndpoints.cs:86-140`) filtra `permissions[]` con
  `entitlementMask.Allows` (más `operator.*` fuera) y arma `roles[].permissions` y `roles[].assignable` con
  `RoleAssignability.OfferedPermissions` (`Modules.Authorization.Application/RoleAssignability.cs`). Con `modules == null`
  (tenant sin fila, sólo con el stub) no filtra nada.
- `RoleReferenceValidator.CheckAsync` usa `RoleAssignability.IsAssignable`; lo llaman `InviteMemberHandler`
  (`InviteMember.cs:229`) y `UpdateMemberRolesHandler` (`UpdateMemberRoles.cs:79`). El `PUT` sólo rechaza los roles **agregados**
  (`UpdateMemberRoles.cs:88-96`), y aceptar una invitación no revalida: **las membresías e invitaciones existentes no se rompen**.
- `ModuleEntitlementMask.Allows` es también la autorización: `AuthorizationService` y `DevelopmentAuthenticationHandler` aplican
  `Apply` a los claims. Por eso no se toca `RequiredModules` ni `Allows`.
- Los 19 permisos registrados con `RequiredModules: []` que tienen capacidad propia (`QepServiceCollectionExtensions.cs:4743-4925`),
  y la clave que revisa su handler:

  | Permisos | Guarda del handler | Clave |
  | --- | --- | --- |
  | `messaging.conversation.read`, `messaging.conversation.manage`, `messaging.campaign.manage`, `messaging.quick_reply.manage`, `messaging.resolution_reason.manage`, `messaging.business_hours.manage`, `messaging.team.manage`, `messaging.template.manage` | `MessagingAuthorization.EnsureAsync` (`MessagingSupport.cs:21`) | `TenantModuleKeys.Messaging` (`messaging`) |
  | `pipeline.deal.read`, `pipeline.deal.manage`, `pipeline.settings.manage` | `PipelineSupport.cs:20` | `TenantModuleKeys.Pipeline` (`pipeline`) |
  | `automations.chatbot.read`, `automations.chatbot.manage` | `AutomationsSupport.cs:24` | `TenantModuleKeys.Automations` (`automations`) |
  | `ai.agent.read`, `ai.agent.manage` | `AiAuthorization` (`AiSupport.cs:20`) | `TenantModuleKeys.Ai` (`ai`) |
  | `ai.copilot.use`, `ai.copilot.manage` | `CopilotAuthorization` (`CopilotAuthorization.cs:20`) | `TenantModuleKeys.Copilot` (`copilot`) |

  Ningún uso de esos permisos funciona sin su clave: los que viven fuera del módulo (`CopilotDirectoryTools.cs:215-216`,
  `SupportReplyRules.cs:98`, `MessagingAssignees.cs:53`) los emparejan con `messaging` o leen lo guardado. `IsEnabled` mira los
  módulos **efectivos** (`TenantModuleSet`), así que `automations` y `ai` ya caen si falta `messaging`.
- Los demás de núcleo son de plataforma y se quedan como están: categorías `Tenancy`, `Storage`, `Platform`, `Operator`
  (`operator.*`, que el catálogo ya oculta como casilla) e `Integrations` (`integrations.connection.read|manage`).
- Ninguna plantilla de rol sembrada concede sólo permisos de estas capacidades (`advisor` lleva `messaging.*` y `pipeline.deal.*`
  junto con permisos de núcleo; las demás no las llevan): **ningún `assignable` de un rol de fábrica cambia**. Sí cambia el de un
  rol custom que sólo conceda permisos de una capacidad apagada, que es la regla ya escrita en
  `.claude/rules/tenancy-y-servicios.md` («vale también para un rol custom de sólo permisos de un módulo apagado»).
- `catalogVersion` describe el catálogo del build y no incluye `RequiredModules` (`RoleCatalog.cs:20-26, 119-173`); el filtro por
  tenant ya existe sin moverlo. El frontend no cachea por versión (`qep-frontend` `develop`: `catalogVersion` sólo se tipa en
  `tenancy.api.ts:47`) y conserva al guardar lo que no muestra (`features/roles/permission-matrix.ts:228-231`).

### Piezas

| Pieza | Capa / módulo | Patrón (nombre del repo) |
| --- | --- | --- |
| `PermissionDefinition.OfferedWith` (`IReadOnlyCollection<TenantModuleKey>`, `init`, por defecto `[]`) | Application / Authorization | Metadato del permiso declarado donde nace, como propiedad `init` no posicional igual que `Shape` (spec 2026-11-16) |
| `ModuleEntitlementMask.IsOffered(string permission, TenantModuleSet modules)` | Application / Authorization | Índice puro y singleton de las `PermissionDefinition` registradas (spec 2026-10-07); `Allows` y `Apply` no cambian |
| `RoleAssignability.OfferedPermissions` con `IsOffered` | Application / Authorization | Regla única compartida por el catálogo y `RoleReferenceValidator` (spec 2026-11-15) |
| `GetCatalogAsync`: el filtro de `permissions[]` con `IsOffered` | Api | Endpoint BFF; el motivo va en el comentario del DTO |
| `OfferedWith = [ModuleKeys.X]` en los 19 registros | Bootstrapper (composition root) | Registro de `PermissionDefinition` en `AddAuthorizationCapability` |
| Prueba que exige `OfferedWith` a todo núcleo que no sea de plataforma | ArchitectureTests | `CompositionRootTests.EveryRegisteredPermissionDeclaresItsShape` |

Semántica: un permiso **se ofrece** en un tenant si `Allows` (sus `RequiredModules` efectivos) **y** todos sus `OfferedWith` están
efectivos. `OfferedWith` no entra en `catalogVersion`, por la misma razón que `RequiredModules`.

### Alternativas descartadas

- **Camino corto: `RequiredModules: [ModuleKeys.Ai]` (y demás) en los 19 registros.** La máscara quitaría el claim y el 403 pasaría
  a `authorization.denied`, rompiendo el contrato de `tenancy.module_not_enabled` y sus pruebas (p. ej.
  `AgentsApiTests.WritingNeedsManageAndTheModule`, `ConversationsApiTests.ModuleOffMissingPermissionAndAnotherTenantAre403WithTheirCode`).
- **Mapa por prefijo o por categoría en el endpoint** (`"ai.copilot." → copilot`): lógica en `Api`, duplicada con
  `RoleReferenceValidator` y frágil (`ai.agent.*` y `ai.copilot.*` comparten categoría `Ai` y clave distinta).
- **Filtrar sólo `permissions[]`:** `roles[]` mostraría permisos que el editor no ofrece y `assignable` diría otra cosa que el 422;
  la regla vive en `RoleAssignability` y no se copia (`.claude/rules/tenancy-y-servicios.md`).
- **Clase nueva (`PermissionOffering`) en vez de un método de la máscara:** un segundo índice de las mismas definiciones, otro
  singleton en DI y la firma de `RoleAssignability` cambiada en sus tres llamadores, para la misma pregunta sobre el mismo índice.
- **`OfferedWith` posicional:** obliga a tocar las ~290 construcciones y las de las pruebas; `Shape` ya fijó el precedente de
  propiedad `init`.

Risk: bajo. Sólo cambia qué se ofrece en el catálogo y qué rol se puede agregar; la autorización y lo guardado no se tocan.

## 3. Código a imitar

| Pieza nueva | Archivo que hace lo mismo |
| --- | --- |
| `OfferedWith` en `PermissionDefinition` | `src/Modules/Authorization/Modules.Authorization.Application/RoleCatalog.cs` (`Shape`, líneas 35-41) |
| `IsOffered` en la máscara | `src/Modules/Authorization/Modules.Authorization.Application/ModuleEntitlementMask.cs` (`Allows`) |
| Pruebas unitarias de la máscara y de asignabilidad | `tests/Modules/Authorization/Modules.Authorization.UnitTests/ModuleEntitlementMaskTests.cs` y `RoleAssignabilityTests.cs` |
| `OfferedWith` en el registro | `src/Bootstrapper/QepServiceCollectionExtensions.cs` (`Shape = new(...)` de cada registro, p. ej. líneas 4885-4894) |
| Prueba de composición que recorre todo lo registrado | `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` (`EveryRegisteredPermissionDeclaresItsShape`, `TheSchedulingRolesAreAssignableOnlyWithTheSchedulingModule`) |
| Prueba HTTP del catálogo con módulo apagado/prendido | `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantModulesApiTests.cs` (`TheCatalogMarksTheCashierUnassignableWithoutPos`, `TheCatalogListsTheTenantCustomRoles`) y `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/TenantModulesQuotationsApiTests.cs` (`TheRoleCatalogHidesThePermissionsOfAModuleThatIsOff`) |
| Prueba HTTP del 422 al invitar | `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/WarehouseRoleTemplatesTests.cs` (`TurningWmsOffMasksTheWarehouseRolePermissionsAndMakesTheRoleUnassignable`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con evidencia literal de RED y GREEN; no inventar (las claves y permisos de este spec salen del
  código citado); la autoridad es el código; commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Convenciones del backend: APIs como BFF, con el motivo escrito en el DTO; aislamiento de tenant (el endpoint ya
  revalida el tenant y responde 403); ningún status armado a mano (el 422 sigue saliendo de `TenantDomainException`).
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador corre build, unitarias e integración filtrada por nombre,
  nunca el gate; `.\scripts\test-feature.ps1` lo corre la sesión que cierra la rama.
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición (no PowerShell `Set-Content`); `dotnet build | tail`
  esconde el exit code; rutas absolutas del worktree.
- `.claude/rules/tenancy-y-servicios.md`: «Un rol que no concede ningún permiso ofrecido en el tenant no se agrega ni se invita»;
  la regla vive en `RoleAssignability` y la comparten `/authorization/catalog` y `RoleReferenceValidator`; una prueba que invite un
  rol de módulo prende el módulo antes. También: toda plantilla es subconjunto de `admin` (no cambia).
- `.claude/rules/pruebas-y-entorno-local.md`: el stub concede sólo los permisos de tenancy por defecto, así que cada prueba pide por
  `X-Permissions` lo que usa (`advisorship.read`, `advisorship.roles.manage`, `advisorship.invite`); y un tenant insertado directo
  no trae los roles de fábrica, por eso las pruebas HTTP registran el tenant con `RegisterAsync`.
- Que estos permisos sean de núcleo para que el 403 salga `tenancy.module_not_enabled` no está en `.claude/rules/` sino en el código
  (`AiPermissions.cs:3-9`, `MessagingPermissions.cs:6`, comentarios de `QepServiceCollectionExtensions.cs:4741-4925`) y en
  `CompositionRootTests` (`The…PermissionsAreCore…`); este cambio lo respeta.
- `docs/atajos.md` del plugin `qcode-dev-ai` (sección «Pruebas»): valores esperados literales, sin dobles fuera de los bordes.

## 5. Archivos

Producción:

- `src/Modules/Authorization/Modules.Authorization.Application/RoleCatalog.cs` — `PermissionDefinition.OfferedWith` con su doc
  (qué es, por qué no es `RequiredModules`, por qué no entra en `CatalogVersion`).
- `src/Modules/Authorization/Modules.Authorization.Application/ModuleEntitlementMask.cs` — segundo índice `_offeredWith` y
  `IsOffered`; el summary dice que `IsOffered` es lo que se ofrece y `Allows` lo que se autoriza.
- `src/Modules/Authorization/Modules.Authorization.Application/RoleAssignability.cs` — `OfferedPermissions` filtra con `IsOffered`;
  summary actualizado.
- `src/Api/AuthorizationCatalogEndpoints.cs` — `Offered` usa `IsOffered`; comentario de `GetCatalogAsync` y de
  `RoleCatalogItemResponse`/`PermissionCatalogItemResponse` con el motivo (BFF).
- `src/Bootstrapper/QepServiceCollectionExtensions.cs` — `OfferedWith = [ModuleKeys.Messaging|Pipeline|Automations|Ai|Copilot]` en
  los 19 registros (líneas 4743-4925) y sus comentarios.
- `.claude/rules/tenancy-y-servicios.md` — una línea: un permiso de núcleo cuyo handler revisa una capacidad declara `OfferedWith`
  con esa clave (lo exige `CompositionRootTests`).
- `README.md` § Módulos por tenant — una frase: el catálogo de roles tampoco ofrece los permisos de núcleo de `messaging`,
  `pipeline`, `automations`, `ai` y `copilot` con la capacidad apagada.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` — sólo si la línea citada de `ModuleEntitlementMask.cs:17`
  se mueve (la evidencia no la verifica una prueba, pero queda exacta).

Pruebas:

- `tests/Modules/Authorization/Modules.Authorization.UnitTests/ModuleEntitlementMaskTests.cs` — casos de `IsOffered`.
- `tests/Modules/Authorization/Modules.Authorization.UnitTests/RoleAssignabilityTests.cs` — asignabilidad con `OfferedWith`.
- `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` — tabla de los 19 permisos con su clave y la regla general.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantModulesApiTests.cs` — catálogo, `/authorization/roles` e invitación
  por HTTP; su `CatalogDto` suma `Permissions`.

## 6. Pasos

Tres bloques, un implementador por bloque (§ Ejecución de planes). Cada paso es un commit; RED con la salida literal.

### Bloque A — Authorization (unitarias)

**Paso 1. `IsOffered` en la máscara.** Primero, en `ModuleEntitlementMaskTests`, con una máscara local que registre
`Definition("ai.agent.read", []) with { OfferedWith = [TenantModuleKeys.Ai] }`, `Definition("automations.chatbot.read", []) with
{ OfferedWith = [TenantModuleKeys.Automations] }` y las existentes:

- `APermissionOfferedWithACapabilityIsNotOfferedWithoutIt`: `IsOffered("ai.agent.read", AllBut(TenantModuleKeys.Ai))` es `false`;
  con `Everything`, `true`.
- `OfferingDoesNotChangeWhatIsAuthorized`: `Apply(["ai.agent.read"], AllBut(TenantModuleKeys.Ai))` sigue siendo
  `["ai.agent.read"]` (criterio 4).
- `ACorePermissionWithoutOfferedWithIsAlwaysOffered`: `IsOffered("tenancy.settings.read", TenantModuleSet.Empty)` es `true`
  (criterio 6).
- `OfferedWithFollowsTheEffectiveModules`: con `TenantModuleSet.FromStored([TenantModuleKeys.Automations])` (contratado sin
  `messaging`), `IsOffered("automations.chatbot.read", …)` es `false`.
- `APermissionThatIsNotAllowedIsNotOffered`: `IsOffered("catalog.product.read", AllBut(TenantModuleKeys.Catalog))`,
  `IsOffered("legacy.unmapped", Everything)` y `IsOffered("pos.sale.read", Everything)` (no registrado) son `false`.

RED: no compila (`OfferedWith` e `IsOffered` no existen); la evidencia es la salida de `dotnet build` del proyecto de pruebas.
GREEN: en `RoleCatalog.cs`, `public IReadOnlyCollection<TenantModuleKey> OfferedWith { get; init; } = [];`. En
`ModuleEntitlementMask`, `private readonly Dictionary<string, IReadOnlyCollection<TenantModuleKey>> _offeredWith` armado de
`registered` igual que `_requiredModules`, y
`public bool IsOffered(string permission, TenantModuleSet modules) => Allows(permission, modules) && _offeredWith.TryGetValue(permission, out var offeredWith) && offeredWith.All(modules.IsEnabled);`.
`registered` se recorre una vez por diccionario: materialízalo (`ToArray()`) antes de armar los dos.

**Paso 2. `RoleAssignability` usa `IsOffered`.** Primero, en `RoleAssignabilityTests`, sumar a `Mask`
`Definition("ai.agent.read", []) with { OfferedWith = [TenantModuleKeys.Ai] }`:

- `ARoleWithOnlyAiAgentPermissionsIsNotAssignableWithoutAi`: `IsAssignable(["ai.agent.read"], TenantModuleSet.Empty, false, Mask)`
  es `false`; con `Everything`, `true` (criterio 3).
- `AMixedRoleOnlyLosesThePermissionsOfACapabilityThatIsOff`: `OfferedPermissions(["ai.agent.read", "tenancy.settings.read"],
  TenantModuleSet.Empty, false, Mask)` es `["tenancy.settings.read"]`.
- `EveryRoleIsAssignableWhenTheTenantIsUnknown` suma `Assert.True(IsAssignable(["ai.agent.read"], null, false, Mask))`.

RED: los dos primeros fallan en la aserción (hoy `Allows` deja pasar `ai.agent.read`). GREEN: en `OfferedPermissions`,
`.Where(permission => modules is null || mask.IsOffered(permission, modules))`; actualizar el summary (ofrecer = máscara por módulos
**y** `OfferedWith`).

### Bloque B — Composición (Bootstrapper y ArchitectureTests)

**Paso 3. Los 19 registros declaran su capacidad.** Primero, en `CompositionRootTests`:

- `TheCorePermissionsOfACapabilityAreOfferedOnlyWithIt` (`[Theory]` con `[InlineData(permiso, clave)]`, 19 filas literales de la
  tabla de § 2: los ocho `messaging.*` → `"messaging"`, los tres `pipeline.*` → `"pipeline"`, los dos `automations.chatbot.*` →
  `"automations"`, `ai.agent.read|manage` → `"ai"`, `ai.copilot.use|manage` → `"copilot"`): la definición registrada
  (`RegisteredPermissionDefinitions()`) tiene `RequiredModules` vacío (la autorización no cambia) y `OfferedWith` igual a
  `[clave]` comparando `Value`.
- `EveryCorePermissionOutsideThePlatformDeclaresItsCapability`: toda definición registrada con `RequiredModules` vacío y `OfferedWith`
  vacío tiene categoría en `{"Tenancy", "Storage", "Platform", "Operator", "Integrations"}`; el mensaje lista las que no. Protege el
  próximo permiso de núcleo con capacidad.
- `TheAdvisorRoleIsStillAssignableWithoutMessagingNorPipeline`: con `FactoryPermissions(provider, "advisor")`, la máscara del
  contenedor y `TenantModuleSet.FromStored(TenantModuleKeys.DefaultForNewTenants)`, `IsAssignable` es `true` y `OfferedPermissions`
  no trae ningún `messaging.*` ni `pipeline.*` (criterio 3).

RED: las 19 filas y la regla general fallan en la aserción (`OfferedWith` vacío). GREEN: `OfferedWith = [ModuleKeys.Messaging]`
(y su clave) junto a `Shape` en cada uno de los 19 registros de `QepServiceCollectionExtensions.cs:4743-4925`, con el comentario
existente ampliado («núcleo para el 403 con su código; `OfferedWith` para que el catálogo sólo lo ofrezca con la capacidad»). Las
pruebas `TheAdminAndAdvisorRolesCarryTheMessagingPermissionsAsCore`, `ThePipelinePermissionsAreCoreAndGoToAdminAndAdvisor`,
`TheAutomationsPermissionsAreCoreAndGoOnlyToAdmin`, `TheAiPermissionsAreCoreAndGoOnlyToAdmin` y
`TheCopilotPermissionsAreCoreAndGoOnlyToAdmin` siguen en verde sin cambios (fijan `RequiredModules` vacío).

**Paso 4. Documentación de la regla.** Sin prueba nueva (es texto): la línea en `.claude/rules/tenancy-y-servicios.md` y la frase en
`README.md` § Módulos por tenant. Commit `docs:` aparte.

### Bloque C — HTTP (integración filtrada por nombre, `Modules.Tenancy.IntegrationTests`)

**Paso 5. El endpoint filtra con `IsOffered`.** Primero, en `TenantModulesApiTests` (el `CatalogDto` suma
`List<CatalogPermissionDto> Permissions` con `record CatalogPermissionDto(string Permission)`); tenant de `RegisterAsync` (el signup
no prende `messaging`, `pipeline`, `automations`, `ai` ni `copilot`), cliente con `"advisorship.read"`:

- `TheCatalogHidesTheCapabilityPermissionsOfATenantWithoutThem`: ningún `permissions[].permission` ni ningún
  `roles[].permissions` empieza por `messaging.`, `pipeline.`, `automations.` ni `ai.`; `permissions[]` sí trae
  `integrations.connection.read`, `integrations.connection.manage` y `tenancy.settings.read`; `advisor` sale `assignable: true` y
  `admin` también (criterios 1, 3 y 6).
- `TheCatalogOffersTheCapabilityPermissionsOnceTheyAreOn`: tras `EnableAsync` de `Messaging`, `Pipeline`, `Automations`, `Ai` y
  `Copilot`, `permissions[]` trae los 19 (lista literal) y `roles` de `admin` también (criterio 2).
- `TurningAiOffHidesOnlyTheAgentPermissions`: con `Messaging`, `Ai` y `Copilot` prendidos y luego `DisableAsync(Ai)`, faltan
  `ai.agent.read|manage` y siguen `ai.copilot.use|manage` y `messaging.conversation.read` (distingue `ai` de `copilot`).

RED: el primero y el tercero fallan en la aserción (el endpoint todavía filtra `permissions[]` con `Allows`; `roles[]` ya filtra
desde el paso 2). GREEN: en `GetCatalogAsync`, `bool Offered(string permission) => modules is null ||
entitlementMask.IsOffered(permission, modules);` y el comentario del método y de los DTO con el motivo («el editor arma la matriz sólo
con lo que viaja acá; un permiso de una capacidad apagada no se ofrece aunque sea de núcleo para la autorización»).

**Paso 6. Lo guardado y la invitación.** Primero, en `TenantModulesApiTests`, cliente con `"advisorship.read"`,
`"advisorship.roles.manage"` y `"advisorship.invite"`:

- `ARoleWithOnlyMessagingPermissionsIsSavedButNotOfferedWithoutMessaging`: `CreateCustomRoleAsync(…, "inbox-only", "Solo bandeja",
  "messaging.conversation.read")` responde 201 (criterio 5, guardar); en el catálogo `inbox-only` sale con `permissions` vacío y
  `assignable: false`; `GET /authorization/roles` devuelve `inbox-only` con `["messaging.conversation.read"]` (criterio 5, lo
  guardado); tras `EnableAsync(Messaging)`, el catálogo lo trae `assignable: true` con ese permiso.
- `InvitingWithAMessagingOnlyRoleWithoutMessagingIsRejected`: con el mismo rol, `POST /memberships` (cuerpo como en
  `WarehouseRoleTemplatesTests`) responde 422 con `tenancy.membership.role_unavailable` (criterio 3).

Estas dos deberían pasar ya con el paso 2: si pasan a la primera, la evidencia de RED es correr las mismas pruebas sobre el commit
del paso 1 (o anotar en el cierre que fijan comportamiento ya cubierto por el paso 2). GREEN: sin cambio de producción.

**Paso 7. Criterio 4 sin cambio.** No se escribe prueba nueva: se corren las existentes que fijan el código del 403 y los claims,
filtradas por nombre: `AgentsApiTests.WritingNeedsManageAndTheModule`,
`ConversationsApiTests.ModuleOffMissingPermissionAndAnotherTenantAre403WithTheirCode`, `TenantModulesApiTests.TheStubMasksARegisteredTenant`
y `TenantModulesQuotationsApiTests.TheRoleCatalogHidesThePermissionsOfAModuleThatIsOff`. Al final del bloque, la clase
`TenantModulesApiTests` completa una vez.

Cobertura: criterio 1 → pasos 1, 3, 5; 2 → 5; 3 → 2, 3, 5, 6; 4 → 1, 3, 7; 5 → 6; 6 → 1, 5; 7 → 5 (misma forma) y § 2
(`catalogVersion` no cambia porque `OfferedWith` no entra en el hash).

## 7. Atajos prohibidos

- Poner `RequiredModules: [ModuleKeys.X]` en los 19 permisos: arregla el catálogo cambiando la autorización y el código del 403.
- Filtrar en `GetCatalogAsync` por prefijo o por `Category` del permiso, o copiar el filtro en `RoleReferenceValidator`: la regla es
  una sola, `RoleAssignability` + `IsOffered`.
- Filtrar sólo `permissions[]` y dejar `roles[]`/`assignable` con el cálculo viejo.
- Tocar `Allows`, `Apply`, `/authorization/roles` o `EnsureKnownPermissions`.
- Meter `OfferedWith` en `ComputeCatalogVersion`.
- Hacer `OfferedWith` posicional, o nullable con un significado nuevo para `null`.
- Pruebas tautológicas: el valor esperado de la tabla del paso 3 y de las listas del paso 5 es literal (sale de esta tarjeta), no se
  calcula leyendo `OfferedWith` de las definiciones. Nada de dobles de `ITenantModules` o de la máscara en la integración: el módulo se
  apaga y prende en la base (`DisableAsync`/`EnableAsync`).
- Ajustar una prueba existente para que pase en vez de entender por qué falla (ninguna debería fallar; si alguna lo hace, es un
  hallazgo para el cierre).

## 8. Lo que queda al criterio del implementador

- El nombre exacto de las pruebas, siempre que diga qué pasa y no cómo.
- Si `IsOffered` reutiliza `Allows` o consulta los dos diccionarios directo, con tal de que `Allows` no cambie.
- La redacción de los comentarios y del texto de la regla y el README, en español colombiano y tuteo.
- Si la `[Theory]` del paso 3 usa `InlineData` o `MemberData`, y si el conjunto de categorías de plataforma vive como constante de
  la prueba.
- Si actualiza la línea de evidencia de `MultiReplicaInventory` cuando la línea 17 de `ModuleEntitlementMask.cs` se mueva.

No hay decisiones de producto abiertas: que un rol custom de sólo permisos de una capacidad apagada deje de poder agregarse es la regla
ya escrita en `.claude/rules/tenancy-y-servicios.md` (spec 2026-11-15) aplicada a «ofrecer» como lo define la tarjeta; se nombra en el
comentario de cierre para que el owner lo vea en «Code Review».

## Notas de cierre

- Son 17 permisos de capacidad, no 19: la tabla de la sección 2 y el código mandan.
- Pruebas de arquitectura modificadas: `CompositionRootTests.cs` (tres pruebas nuevas del paso 3) y `MultiReplicaInventory.cs`
  (líneas de evidencia que se movieron en `ModuleEntitlementMask.cs` y `RoleCatalog.cs`).
