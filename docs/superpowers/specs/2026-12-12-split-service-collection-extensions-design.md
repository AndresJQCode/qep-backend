# Partir `QepServiceCollectionExtensions` por módulo y centralizar los namespaces de advisory lock

Tarjeta: Trello `90kCT8jL`, «[backend] Partir QepServiceCollectionExtensions (6 332 líneas) y unificar los *MemberDirectory».
Rama: `refactor/split-service-collection-extensions`, desde `develop` `433258b33`. Sin migraciones, sin contrato HTTP nuevo,
sin permiso nuevo.

## 1. Qué y por qué

Pedido literal de la tarjeta (casos):

> 1. **`src/Bootstrapper/QepServiceCollectionExtensions.cs`** tiene 6 332 líneas, y `AddQepPlatform` es un solo método de unas
>    3 500. Lo tocaron 674 commits en 60 días: es el mayor foco de choques de merge entre ramas en paralelo. Partirlo en un
>    `Add<Modulo>()` por módulo, con las políticas de permiso de cada módulo junto a él. La regla «constante + política» sigue
>    igual, sólo cambia de archivo.
> 2. **`*MemberDirectory`** (unos 15 adaptadores) ya divergieron. A un miembro sin nombre algunos lo muestran como «Sin nombre»
>    (Hr, Loans y 5 más), otros con su correo (Messaging, Pipeline, Shopify y 2 más) y Wms y Purchases lo omiten. Hay que decidir
>    un solo criterio y aplicarlo con un helper compartido en Bootstrapper. Elegir ese criterio puede ser una decisión de
>    producto: si lo es, preguntar.
> 3. El namespace de advisory lock `20261117` está repetido (`CompanyDefaultTaxRates` y `CopilotAskLock`). Centralizar los
>    namespaces en una sola clase de constantes.
>
> Limpieza local: `src/Modules/Billing` y `src/Modules/Pricing` sólo tienen `bin/obj` sin versionar: se pueden borrar sin riesgo
> en cada checkout.

Verificado en el código (`develop` `433258b33`):

- El archivo tiene **6 368 líneas** (`wc -l`), no 6 332. `AddQepPlatform` va de la línea 108 a la 3628 (**3 521 líneas**, ✓). Le
  siguen `AddAuthorizationCapability` (3633-5654: el rol `admin`, 7 `RoleTemplate` y **146** `PermissionDefinition`),
  `AddAuthentication` (5657-5765), `AddApiKeyScheme`, `Coalesce` y `AddAuthorization` (5780-6351: la política de respaldo y una
  `AddPolicy` por permiso), más los dos helpers `AddPermissionRequirement`/`AddAnyPermissionRequirement`.
- `git log --since="60 days ago"` sobre el archivo da **682** commits hoy (845 en total); la cifra de la tarjeta era de otro día.
- `20261117` está repetido: `CompanyDefaultTaxRates.LockNamespace` (`src/Bootstrapper/CompanyDefaultTaxRates.cs:36`, segunda
  clave `hashtext(tenantId)`) y `CopilotAskLock.Namespace` (`src/Modules/Ai/Modules.Ai.Infrastructure/Persistence/CopilotAskLock.cs:13`,
  segunda clave `hashtext(tenantId:userId)`). El comentario de `CompanyDefaultTaxRates` dice que «no la usa ningún otro candado»
  (falso) y `ConnectionSlotsLockTests.TheCopilotAskingNamespaceIsNotUsedByAnyOtherTwoKeyLock` no incluye a `CompanyDefaultTaxRates`
  en su lista, por eso no lo vio. Las claves de texto son distintas: hoy sólo chocan si coincide el hash de 32 bits (una espera
  espuria, no un error de datos).
- Los namespaces de dos claves hoy viven en 14 constantes repartidas en 9 proyectos (ver § 5). La forma de una clave (`bigint`,
  `hashtextextended(…, 0)`, `ReferenceLock`, `GeographyUnitOfWork`, `PosSaleIdLock`, `UserLifecycleLockKey`) es otro espacio de
  claves de Postgres y no entra en el catálogo.
- `src/Modules/Billing` y `src/Modules/Pricing` no existen en el worktree (no hay nada versionado ahí). La limpieza local no
  entra al diff.

**Alcance de este spec: casos 1 y 3.** El caso 2 cambia el texto que ven los usuarios: es decisión de producto y va en tarjeta
aparte. Este spec sólo deja la divergencia verificada y una recomendación (§ 2.4).

Criterios de aceptación:

- **CA-1.** `AddQepPlatform` queda como orquestador: llama un método por módulo (y uno por cada pieza transversal) y no registra
  servicios de ningún módulo en su cuerpo. Cada módulo tiene su archivo `src/Bootstrapper/Registration/<Modulo>Registration.cs`
  con sus registros, sus `PermissionDefinition` y sus políticas.
- **CA-2.** El registro DI no cambia: el mismo multiconjunto de `ServiceDescriptor` y, **por cada tipo de servicio, el mismo
  orden** (lo que deciden `IEnumerable<T>`, «el último gana», `TryAdd`, el orden de arranque de los `IHostedService` y los
  decoradores). Lo demuestra una prueba de caracterización contra una foto tomada de `develop` antes de mover nada.
- **CA-3.** Las políticas de autorización no cambian: el mismo conjunto de nombres, cada una con los mismos requisitos, y la
  misma política de respaldo. Lo demuestra la misma prueba de caracterización.
- **CA-4.** La regla «constante + política» sigue igual y queda amarrada: una prueba permanente falla si una `PermissionDefinition`
  registrada no tiene su política (salvo las excepciones que ya existan hoy, listadas con su motivo).
- **CA-5.** Todos los namespaces de advisory lock de dos claves viven en una sola clase de constantes; las constantes de cada
  módulo apuntan a ella. Ningún valor se repite: `CompanyDefaultTaxRates` pasa a un namespace propio. Una prueba lo amarra y otra
  falla si aparece un namespace numérico declarado fuera del catálogo.
- **CA-6.** `ArchitectureTests` sigue en verde (incluidas `CompositionRootTests` y `MultiReplicaInventoryTests`), y la
  documentación que nombra `QepServiceCollectionExtensions` como el lugar de los registros o las políticas se corrige.

`Prototipo: no aplica`
`Necesidad: no aplica`
`Evidencia: ninguna`

## 2. Diseño

### 2.1 Partición del composition root (caso 1)

Capa: composition root (`src/Bootstrapper`). Patrón del repo: **extensión de registro en archivo propio con una sola línea en el
orquestador**, el mismo de `ShopifyOrderEditsRegistration.AddShopifyOrderEditDecisions` («Archivo propio y una sola línea en
`QepServiceCollectionExtensions`») y de `ValkeyServiceCollectionExtensions.AddQepValkey`.

**El orden importa y no es el de los módulos.** Hoy `AddQepPlatform` corre por fases, y dentro de cada fase los módulos van en un
orden distinto:

| Fase | Líneas hoy | Contenido | Orden de módulos |
| --- | --- | --- | --- |
| Núcleo | 114-139 | `IHttpContextAccessor`, `IClock`, optimizador de imágenes, `AddQepExecutionContext`, API externa, `AddQepValkey`, `IRequestDispatcher` | — |
| A. Casos de uso | 139-~2600 | handlers `IQueryHandler`/`ICommandHandler` y algunos puertos | Tenancy/Operador, Storage, Catalog, Companies, Suppliers, ApiAccess, ServiceContracts, Loans, Hr, Payroll, Scheduling, Purchases, Wholesale, Support, Wms, Pos, Customers, Geography, Quotations… |
| B. Validadores | ~2600-2620 | `AddValidatorsFromAssembly*` | propio |
| C. Infraestructura | 2621-2830 | `Add<Modulo>Infrastructure` y, pegado a algunos, lo que exige ir justo después (`AddLegalParameterCache` tras Hr, Ai, Siigo y Coordinadora con sus handlers) | Audit, Tenancy, Identity, Notifications, Storage, Catalog, Companies, Suppliers, ApiAccess, ServiceContracts, Loans, Hr, Payroll, Scheduling, Purchases, Wholesale, Support, Store, Buyers, Wms, Customers, Geography, Quotations, Reporting, Platform, Pos, Integrations, Messaging, Pipeline, Automations, Ai, Shopify, Siigo, Coordinadora |
| D. Adaptadores | 2830-3600 | adaptadores de Bootstrapper y extensiones (`AddShopifyWebhookProcessing`, `AddShopifyWebhookWorker`, `AddAppRealtime`, `AddHttpClient` del bloque HTTP…) | por consumidor, otro orden |
| Cola | 3600-3627 | `SeedOptions`, `ExportLoadSeedWorker`, `AddAuthorizationCapability`, `DeploymentInfo`, `AddQepObservability`, `AddAuthentication`, `AddAuthorization`, `QueueDoorbellRegistration` (**último a propósito**) | — |

Dependencias de orden verificadas (las que un `Add<Modulo>()` monolítico rompería):

1. **`IHostedService`**: arrancan en orden de registro. Los de cada `Add<Modulo>Infrastructure` siguen el orden de la fase C, y
   los de Shopify en fase D (`AddShopifyWebhookWorker`, `AddShopifyReconcileWorker`, líneas ~2901-2920) van **después** de la
   infraestructura de Siigo y Coordinadora. `QueueSamplerWorker` y `ExternalApiCallLogWriter` (3119-3123) y `ExportLoadSeedWorker`
   (3610) van después de todos.
2. **`TryAdd` en un módulo y el registro que lo gana en Bootstrapper**: la reacción de pedidos de Shopify va antes de
   `AddShopifyWebhookProcessing` (2890-2893); el adaptador de la línea 3529 va después de `AddQuotationsInfrastructure`, que dejó
   el respaldo con `TryAdd`; `PaymentProofsOptionsValidator` (3575) se suma con `AddSingleton` al validador de Quotations.
3. **Decoradores**: `AddLegalParameterCache` envuelve el `ILegalParameterSource` de `AddHrInfrastructure` (2634);
   `QueueDoorbellRegistration.AddQueueDoorbellInterceptor` recorre los `DbContext` ya registrados (3626).
4. **Colecciones en orden**: `INewTenantProvisioning` (roles primero, luego Quotations: 2243-2244), `IExportJobProcessor`
   (cotizaciones, luego pedidos: 3581-3584), `IUserReferenceProbe` (5 en 3210-3214), `ITaskClosedHook` (el de dependientes al
   final, `CompositionRootTests.TheWmsTaskClosedHooksIncludeTheCrossDockAndEndWithTheDependents`), y las 146 `PermissionDefinition`
   y 7 `RoleTemplate` (`IEnumerable` en `RoleCatalog`, `ModuleEntitlementMask`, `TenantRoleSeeder`).

**Diseño elegido: partición por módulo que conserva las fases.** Cada archivo `Registration/<Modulo>Registration.cs` es una
`internal static class` con hasta cuatro métodos, todos con el sufijo `Module` para no chocar con extensiones existentes
(`AddAuthorization`, `AddCatalogInfrastructure`…):

- `Add<Modulo>Module(this IServiceCollection, IConfiguration)`: la parte del módulo en las fases A y B.
- `Add<Modulo>ModuleAdapters(this IServiceCollection, IConfiguration)`: la parte del módulo en las fases C (lo que va pegado tras
  su infraestructura) y D.
- `Add<Modulo>ModulePermissions(this IServiceCollection)`: sus `PermissionDefinition`.
- `Add<Modulo>ModulePolicies(this AuthorizationBuilder)`: sus `AddPolicy`.

Un registro pertenece al módulo dueño **del tipo de servicio** (el puerto o el comando), no al del adaptador: los cinco
`IUserReferenceProbe` son del dueño de ese puerto y quedan juntos, los dos `INewTenantProvisioning` son de Tenancy. Lo que no es de
ningún módulo (núcleo, observabilidad, despliegue, semillas, runner de exportaciones, realtime) va en
`Registration/PlatformCoreRegistration.cs`, y la autenticación a `Authentication/QepAuthenticationRegistration.cs` (la carpeta ya
existe). El rol `admin`, las `RoleTemplate`, la política de respaldo y los helpers de requisito van en
`Registration/AuthorizationRegistration.cs` (el módulo Authorization es el dueño de `RoleDefinition` y `RoleTemplate`).

`AddQepPlatform` queda como una lista de llamadas en el orden de hoy: núcleo; fase A por módulo; fase C (cada
`Add<Modulo>Infrastructure` sigue en el orquestador, una línea cada una, seguida del `Add<Modulo>ModuleAdapters` cuando lo de la
fase D de ese módulo puede ir ahí sin cambiar el orden por tipo); fase D en su orden para el resto; cola. `AddAuthorizationCapability`
llama los `Add<Modulo>ModulePermissions` en el orden actual de las definiciones (Tenancy, Storage, Catalog, Companies, Customers,
Quotations/Orders, Reporting, Platform, Pos, Operador, Integrations, Messaging, Pipeline, Automations, Ai, Suppliers, Purchases,
Wholesale, Siigo, Coordinadora, ApiAccess, ServiceContracts, Loans, Hr, Payroll, Scheduling, Support, Store, Wms; el bloque de
permisos de operador aparece en dos tramos y se respeta así). Si la parte de un módulo en una fase no es contigua hoy y juntarla
cambia el orden por tipo, se parte en dos llamadas: manda la prueba de caracterización, no la estética.

**La prueba es de caracterización** (refactor sin cambio de comportamiento):
`CompositionRootSnapshotTests` arma `AddQepPlatform` como `CompositionRootTests.BuildPlatformServices` y compara contra dos fotos
de texto tomadas en `develop` antes de mover nada:

- `composition-root.services.txt`: una línea por descriptor, agrupada por `ServiceType` (orden alfabético entre tipos) y **en orden
  de registro dentro de cada tipo**, con `ServiceType | Lifetime | ServiceKey | implementación`. La implementación es el
  `ImplementationType`; para una instancia, su tipo más su identidad legible (`PermissionDefinition` → la clave del permiso,
  `RoleDefinition`/`RoleTemplate` → su clave, otras → el tipo); para una fábrica, `factory:` + `Method.ReturnType` del delegado.
  **Nunca** `Method.Name`: los nombres generados por el compilador cambian al mover la lambda de método.
- `composition-root.policies.txt`: una línea por política (nombre ordinal), con sus esquemas y requisitos (`DenyAnonymous`,
  `ClaimsAuthorizationRequirement` con tipo de claim y valores permitidos en orden), más la política de respaldo. Los nombres salen
  de la propiedad no pública `PolicyMap` de `AuthorizationOptions` (por reflexión, como `ConnectionSlotsLockTests` lee constantes
  internas); se confirma el nombre en la versión de ASP.NET del repo.

La foto entra en un commit propio, antes de mover código. Al final de la rama la prueba de caracterización **se borra** junto
con sus fotos: si quedara, cada rama que registra algo tendría que regenerar el mismo archivo y la tarjeta cambiaría un foco de
choques por otro. Lo permanente es la prueba de CA-4 (toda `PermissionDefinition` tiene su política), que protege la regla y no
la forma.

Alternativas descartadas:

- **Un `Add<Modulo>()` monolítico por módulo, llamado en el orden de la fase C** (lo literal de la tarjeta, el camino corto):
  mueve los workers de Shopify antes de la infraestructura de Siigo y Coordinadora y reordena colecciones; cambia el arranque sin
  que ninguna prueba vigente lo note. Sólo con aprobación del owner y aceptando ese cambio.
- **Archivos `partial` de `QepServiceCollectionExtensions`**: parte el archivo pero `AddQepPlatform` sigue siendo un método único
  y el choque de merge sigue en él.
- **Mover los registros a cada `Add<Modulo>Infrastructure` de los módulos**: los adaptadores de Bootstrapper cruzan módulos y
  los módulos no pueden referenciarse (`ArchitectureTests`): es un cambio de arquitectura.
- **Dejar la prueba de caracterización para siempre**: ver arriba, recrea el foco de choques.

### 2.2 Catálogo de namespaces de advisory lock (caso 3)

Capa: `BuildingBlocks.Application`, donde ya vive `ConversationBotLock` (el precedente de un namespace compartido entre módulos).
Todos los proyectos que declaran un namespace lo referencian (directo o por `BuildingBlocks.Infrastructure`): no hay referencia
nueva. Se crea `public static class AdvisoryLockNamespaces` con una `const int` por candado de dos claves, con su doc (quién lo
toma y con qué segunda clave). Las constantes actuales **se quedan** y pasan a ser alias
(`public const int Namespace = AdvisoryLockNamespaces.CopilotAsk;`), como ya hace `AutomationsConversationLock.Namespace =
ConversationBotLock.Namespace`: no se tocan los ~40 sitios que arman el SQL ni las pruebas que leen esas constantes.

Valores (todos los de hoy, sin cambio salvo uno): `TenantChange` 20261008, `ConversationBot` 20261022 (también Automations, a
propósito), `ShopifyToken` 20261112, `Startup` 20261113, `InstagramToken` 20261114, `ConnectionSlots` 20261115, `CopilotAsk`
20261117, `ShopifyProduct` 20261118, `SiigoInvoice` 20261119, `CoordinadoraShipment` 20261121, `EmailChallengeIssuance` 20261131,
`CompanyProvisioning` 20261132, `Wms` 7401 y **`CompanyDefaultTaxRates` 20261133 (nuevo)**. Se mueve `CompanyDefaultTaxRates` y no
el del copiloto porque su comentario es el que estaba mal y el del copiloto ya tenía prueba propia; 20261133 sigue la serie
no-fecha de 20261131/20261132 (el comentario de `EmailChallengeIssuanceLock` explica por qué no se usa la fecha).

`Risk:` durante el rollout un pod viejo toma `(20261117, tenant)` y uno nuevo `(20261133, tenant)` para sembrar el IVA por
defecto: no se excluyen. Lo que se pierde es la espera; dos siembras simultáneas del mismo tenant chocan con
`IX_tax_rates_tenant_name_percentage_base` y una de las dos falla con su error de siempre. Ventana de un rollout, sin datos malos.

Alternativas descartadas: dejar las constantes donde están y sólo arreglar el valor (no cumple «centralizar»); reemplazar cada
uso por la constante central (toca ~40 sitios y pruebas sin ganar nada sobre el alias); poner el catálogo en Bootstrapper (los
módulos no lo ven).

### 2.3 Lo que no cambia

Ningún contrato HTTP, permiso, ruta, nombre de política, lifetime ni orden de registro. `QepServiceCollectionExtensions` conserva
su nombre (lo usan `typeof(...)` en `ArchitectureTests` y `Program.cs`).

### 2.4 Caso 2: divergencia de `*MemberDirectory` — **Decisión pendiente del owner; va en tarjeta aparte**

Verificado en `src/Bootstrapper/` (`develop` `433258b33`). «Sin nombre» = la membresía tiene `DisplayName` vacío.

| Adaptador | Puerto / consumidor | Qué hace con un miembro sin nombre |
| --- | --- | --- |
| `HrMemberDirectory.cs:17,87` | Hr | «Sin nombre» |
| `LoansMemberDirectory.cs:22,78` | Loans | «Sin nombre» |
| `SchedulingMemberDirectory.cs:17,47` | Scheduling | «Sin nombre» |
| `ServiceContractsMemberDirectory.cs:24,88` | ServiceContracts | «Sin nombre» (y el correo aparte, en otro campo) |
| `StoreMemberDirectory.cs:12,29` | Store | «Sin nombre» |
| `SupportMemberDirectory.cs:21,120` | Support | «Sin nombre» |
| `WholesaleMemberDirectory.cs:16,27` (`List…`) | Wholesale | «Sin nombre» |
| `WholesaleMemberDirectory.cs:49` (`FindNames…`) | Wholesale | lo omite (el mismo archivo hace las dos cosas) |
| `PurchasesMemberDirectory.cs:31` | Purchases | lo omite; el composer de Purchases pone «Sin nombre» |
| `WmsMemberDirectory.cs:32` | Wms | lo omite; los consumidores ponen «Sin nombre» (`WarehouseOperators.cs:101`), `""` (`AdjustmentDtos.cs:195`) o `null` (`InboundDocumentComposer.cs:122`) |
| `PayrollMemberDirectory.cs:21` | Payroll | `null` |
| `ShopifyMemberDirectory.cs:24-27,46-49` | Shopify | correo; sin correo, `null`/omitido |
| `MessagingMemberNames.cs:39-42` (lista) | Messaging y Pipeline (`IPipelineMemberNames`, línea 3106) | correo |
| `MessagingMemberNames.cs:54-55` (`FindDisplayNameAsync`) | Messaging | `null`, **sin** correo (el mismo archivo hace las dos cosas) |
| `MessagingAssignees.cs:40-41` | Messaging y Automations (`AutomationMembers`) | correo |
| `CustomersAuthorNames.cs:36-38` | Customers | correo |
| `IntegrationsConnectionAuthorNames.cs:35-37` | Integrations | correo |
| `CopilotMemberNames.cs:35-37` | Ai | correo |
| `PosCashierLookup.cs:23-30` | Pos | correo; sin correo, «Cajero» |
| `SiigoMemberDirectory.cs:30-31` | Siigo | nombre crudo (vacío) y el correo en otro campo; decide el frontend |
| `PipelineActiveMembers.cs` | Pipeline | no resuelve nombres (sólo ids activos) |

Recomendación (para que el owner decida): un helper `MemberDisplayName.Resolve(displayName, email)` en Bootstrapper con la regla
**`DisplayName` → correo → «Sin nombre»** en todo lo que ve el equipo del tenant en la consola (que es la mayoría y ya es la regla
de `CustomersAuthorNames`, `MessagingAssignees` y Pos), y **«Sin nombre» sin correo** donde el nombre sale del tenant (tienda
pública, correos o PDF a clientes: `StoreMemberDirectory`, lo que Support y Wholesale mandan afuera), porque el correo de un
miembro no se le muestra a un tercero. Pos conserva «Cajero» como último recurso si el owner lo quiere. Los adaptadores que omiten
pasan a devolver el rótulo, para que ningún composer tenga que inventarlo. Es decisión de producto (cambia el texto visible y
dónde aparece un correo): no se implementa en esta tarjeta.

## 3. Código a imitar

- Archivo de registro por área con una línea en el orquestador: `src/Bootstrapper/ShopifyOrderEditsRegistration.cs` y
  `src/Bootstrapper/Valkey/ValkeyServiceCollectionExtensions.cs` (`AddQepValkey`).
- Armar el contenedor real en una prueba: `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs`
  (`BuildPlatformServices`, `MinimalConfiguration`, `TestHostEnvironment`) y `TheCostAndMarginPoliciesAreRegistered` (resolver una
  política por `IAuthorizationPolicyProvider`).
- Leer un archivo del repo desde una prueba: `MultiReplicaInventoryTests.RepositoryFile`
  (`tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventoryTests.cs:648`).
- Leer constantes internas por reflexión y amarrar namespaces distintos: `tests/Bootstrapper/Bootstrapper.UnitTests/ConnectionSlotsLockTests.cs`.
- Constante de namespace compartida y alias: `src/BuildingBlocks/BuildingBlocks.Application/ConversationBotLock.cs` y
  `src/Modules/Automations/Modules.Automations.Infrastructure/Persistence/AutomationsConversationLock.cs:14`.

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: «Un permiso nuevo necesita dos mitades» (constante + política, síntoma 500). Su texto
  nombra `AddAuthorization (QepServiceCollectionExtensions)`: se corrige al archivo nuevo.
- `CLAUDE.md` § Reglas duras: TDD obligatorio con evidencia literal; no inventar; la autoridad es el código; commits con
  `Session:` y `Co-Authored-By:`; nada en `main`.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición, nunca `Get-Content`/`Set-Content` (mojibake en las
  tildes de los `DisplayName` y descripciones de permisos que se mueven); `dotnet build | tail` esconde el exit code; un
  subagente en worktree usa rutas absolutas y `Set-Location` al worktree.
- `CLAUDE.md` § Ejecución de planes: por bloques, un commit por tarea, el gate lo corre quien cierra la rama.
- `.claude/rules/tenancy-y-servicios.md`: las `RoleTemplate` son subconjunto de `admin`
  (`CompositionRootTests.EveryRoleTemplateIsASubsetOfAdmin`); su `paths` incluye `src/Bootstrapper/QepServiceCollectionExtensions.cs`
  y el texto dice que las plantillas están ahí: se actualiza al archivo nuevo.
- `.claude/rules/build-y-despliegue.md`: `MultiReplicaInventory` lleva evidencia «archivo:línea»; la de `IImageOptimizer`
  (`MultiReplicaInventory.cs:360`) apunta a `QepServiceCollectionExtensions.cs:121` y se corrige. Candado de arranque
  `(20261113, 1)`: el valor no cambia.
- `.claude/rules/sql-entre-modulos.md` (paths `src/Bootstrapper/**`): no se toca SQL; mover adaptadores de registro no cambia sus
  columnas.
- `.claude/rules/soporte-tickets.md:16`: nombra `QepServiceCollectionExtensions` para `SupportPolicies`; se corrige.
- `.claude/rules/ai-copiloto.md`, `shopify.md`, `quotations-pos-catalog.md`, `wms.md`: se leen antes de mover el registro de esos
  módulos (cargan con sus paths); ninguna regla de módulo cambia de contenido salvo una referencia de archivo.
- `docs/atajos.md` del plugin `qcode-dev-ai` 0.33.0: la regla «el camino que respeta los patrones aunque sea más largo».

## 5. Archivos

Crear:

- `tests/ArchitectureTests/ArchitectureTests/CompositionRootSnapshotTests.cs`: prueba de caracterización de descriptores y
  políticas (temporal, se borra en la última tarea), con un modo para escribir las fotos (p. ej. variable de entorno
  `QEP_WRITE_COMPOSITION_SNAPSHOT=1`) que nunca corre en el gate.
- `tests/ArchitectureTests/ArchitectureTests/Snapshots/composition-root.services.txt` y
  `.../composition-root.policies.txt`: las fotos tomadas de `develop` (temporales, mismo destino).
- `tests/ArchitectureTests/ArchitectureTests/PermissionPolicyCoverageTests.cs`: permanente; toda `PermissionDefinition`
  registrada resuelve una política que exige ese permiso.
- `src/BuildingBlocks/BuildingBlocks.Application/AdvisoryLockNamespaces.cs`: el catálogo.
- `tests/ArchitectureTests/ArchitectureTests/AdvisoryLockNamespaceTests.cs`: valores distintos y ningún namespace numérico fuera
  del catálogo.
- `src/Bootstrapper/Registration/<Modulo>Registration.cs`, uno por módulo con algo que registrar (hoy 35: Audit, Authorization,
  Tenancy, Identity, Notifications, Storage, Catalog, Companies, Suppliers, ApiAccess, ServiceContracts, Loans, Hr, Payroll,
  Scheduling, Purchases, Wholesale, Support, Store, Buyers, Wms, Customers, Geography, Quotations, Reporting, Platform, Pos,
  Integrations, Messaging, Pipeline, Automations, Ai, Shopify, Siigo, Coordinadora). Uno sin nada propio no se crea.
- `src/Bootstrapper/Registration/AuthorizationRegistration.cs`: `AddAuthorizationCapability` (rol `admin`, `RoleTemplate`,
  servicios de Authorization), política de respaldo, `AddPermissionRequirement`/`AddAnyPermissionRequirement` (internal) y el
  orden de llamadas a los `…ModulePermissions` y `…ModulePolicies`.
- `src/Bootstrapper/Registration/PlatformCoreRegistration.cs`: núcleo, cola (semillas, exportaciones, despliegue, observabilidad).
- `src/Bootstrapper/Authentication/QepAuthenticationRegistration.cs`: `AddAuthentication` (renombrado `AddQepAuthentication`),
  `AddApiKeyScheme`, `Coalesce`.

Modificar:

- `src/Bootstrapper/QepServiceCollectionExtensions.cs`: queda el orquestador (`AddQepPlatform`) con las llamadas en el orden de
  hoy y los comentarios de orden que expliquen cada dependencia de § 2.1.
- `src/Bootstrapper/CompanyDefaultTaxRates.cs`: `LockNamespace = AdvisoryLockNamespaces.CompanyDefaultTaxRates` y comentario
  corregido.
- Las 13 constantes restantes, a alias del catálogo: `src/Bootstrapper/ConnectionSlotsLock.cs`, `src/Bootstrapper/Startup/StartupLock.cs`,
  `src/BuildingBlocks/BuildingBlocks.Application/ConversationBotLock.cs`, `src/Modules/Ai/Modules.Ai.Infrastructure/Persistence/CopilotAskLock.cs`,
  `src/Modules/Companies/Modules.Companies.Application/CompanyProvisioning.cs`, `src/Modules/Coordinadora/Modules.Coordinadora.Application/ICoordinadoraUnitOfWork.cs`,
  `src/Modules/Identity/Modules.Identity.Infrastructure/Persistence/EmailChallengeRepository.cs`,
  `src/Modules/Integrations/Modules.Integrations.Infrastructure/Persistence/InstagramTokenLock.cs` y `ShopifyTokenLock.cs`,
  `src/Modules/Shopify/Modules.Shopify.Application/IShopifyUnitOfWork.cs`, `src/Modules/Siigo/Modules.Siigo.Application/ISiigoUnitOfWork.cs`,
  `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenantChangeLock.cs`,
  `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/WmsUnitOfWork.cs`. Sus comentarios con listas de valores se reemplazan
  por «ver `AdvisoryLockNamespaces`».
- `tests/Bootstrapper/Bootstrapper.UnitTests/ConnectionSlotsLockTests.cs`: se borra; su invariante (namespaces distintos) lo cubre
  `AdvisoryLockNamespaceTests` sobre el catálogo completo.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs:360`: la evidencia «archivo:línea» del optimizador.
- `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs:72,255`: los mensajes que nombran el archivo.
- Comentarios en `src/**` que dicen «en `QepServiceCollectionExtensions`» (13 archivos hoy, `grep -rl QepServiceCollectionExtensions src`)
  cuando hablan del lugar del registro.
- `CLAUDE.md` (línea 247), `README.md` (líneas 421, 3316, 5297), `.claude/rules/tenancy-y-servicios.md` (paths y línea 26),
  `.claude/rules/soporte-tickets.md:16`.

No se toca: `docs/estado.md` ni su registro (se actualizan en `develop` al mergear).

## 6. Pasos

Tres bloques, un implementador, un commit por tarea. Cada tarea deja la solución compilando (`dotnet build src/Api` sin pipe) y
`CompositionRootSnapshotTests` en verde desde la tarea 1. Las pruebas de `ArchitectureTests` y `Bootstrapper.UnitTests` no levantan
contenedores: se corren completas al final de cada bloque; la integración no hace falta (no cambia comportamiento) y queda para el
gate.

### Bloque 1 — red de seguridad y caso 3

1. **Foto del composition root (CA-2, CA-3).** Prueba primero: `CompositionRootSnapshotTests.TheRegisteredServicesMatchTheSnapshot`
   (afirma que el texto de descriptores, agrupado por tipo y en orden dentro de cada tipo, es igual a
   `composition-root.services.txt`) y `TheAuthorizationPoliciesMatchTheSnapshot` (mismo con políticas). RED: fallan porque las
   fotos no existen (evidencia: el `FileNotFoundException` literal). Cambio: generar las fotos con el modo de escritura **sobre el
   código sin tocar** y commitearlas. GREEN: las dos pasan. Evidencia extra de que la prueba sirve (no se commitea): invertir en
   local las líneas 2243-2244 (`INewTenantProvisioning`) y mostrar el fallo de la prueba de servicios; quitar en local una
   `AddPolicy` y mostrar el de políticas; revertir.
   Commit: `test(bootstrapper): snapshot the composition root before splitting it`.
2. **Toda `PermissionDefinition` tiene política (CA-4).** Prueba primero:
   `PermissionPolicyCoverageTests.EveryRegisteredPermissionHasItsPolicy` (por cada `PermissionDefinition` del contenedor,
   `IAuthorizationPolicyProvider.GetPolicyAsync(clave)` no es `null` y exige el claim `permission` con esa clave). Es una prueba
   nueva sobre código que ya cumple: su RED se demuestra quitando en local una `AddPolicy` (fallo literal) y revirtiendo. Si sobre
   el código sin tocar encuentra permisos sin política, **no se agregan políticas** (sería cambiar comportamiento): se listan como
   excepciones explícitas en la prueba, cada una con su motivo leído en el código, y se nombran en el cierre.
   Commit: `test(authorization): every registered permission resolves its policy`.
3. **Catálogo de namespaces (CA-5).** Prueba primero: `AdvisoryLockNamespaceTests.EveryTwoKeyNamespaceIsUnique` (las `const int`
   de `AdvisoryLockNamespaces` no repiten valor) y `NoTwoKeyNamespaceIsDeclaredOutsideTheCatalog` (ningún `.cs` de `src/`, salvo
   el catálogo y las migraciones, declara `const int …Namespace = <dígitos>`; lee los archivos con `RepositoryFile`). RED: no
   compila sin `AdvisoryLockNamespaces` (evidencia: la salida del build); con el catálogo y aún sin alias, la segunda falla
   nombrando los 14 archivos. Cambio: crear el catálogo, pasar las 14 constantes a alias, `CompanyDefaultTaxRates` a 20261133,
   corregir los comentarios con listas de valores, borrar `ConnectionSlotsLockTests`. GREEN: las dos pasan y
   `CompositionRootSnapshotTests` sigue en verde.
   Commit: `refactor(locks): centralize two-key advisory lock namespaces`.

Fin de bloque: `ArchitectureTests` y `Bootstrapper.UnitTests` completos; revisión del bloque.

### Bloque 2 — autorización y autenticación fuera del archivo

4. **Autenticación a su archivo.** Sin prueba nueva: la cubren `CompositionRootSnapshotTests` (descriptores de los esquemas) y las
   pruebas de auth existentes. Cambio: mover `AddAuthentication`, `AddApiKeyScheme` y `Coalesce` a
   `Authentication/QepAuthenticationRegistration.cs`, llamada idéntica desde el orquestador. GREEN: la foto no cambia.
   Commit: `refactor(bootstrapper): move authentication registration to its own file`.
5. **Permisos y políticas por módulo (CA-1, CA-3, CA-4).** Pruebas que mandan: `TheAuthorizationPoliciesMatchTheSnapshot`,
   `TheRegisteredServicesMatchTheSnapshot` (orden de `PermissionDefinition` y `RoleTemplate`) y
   `EveryRegisteredPermissionHasItsPolicy`. Cambio: crear `Registration/AuthorizationRegistration.cs` (rol `admin`, plantillas,
   servicios de Authorization, política de respaldo, helpers) y, en cada `Registration/<Modulo>Registration.cs`,
   `Add<Modulo>ModulePermissions` y `Add<Modulo>ModulePolicies` con lo de ese módulo copiado tal cual (descripciones y
   `DisplayName` sin tocar un carácter). `AddAuthorizationCapability` y la nueva `AddQepAuthorization` llaman en el orden de hoy.
   GREEN: las tres pasan; `EveryRoleTemplateIsASubsetOfAdmin` y el resto de `CompositionRootTests` siguen en verde.
   Commit: `refactor(bootstrapper): register permissions and policies per module`.

Fin de bloque: `ArchitectureTests` completo; revisión del bloque.

### Bloque 3 — `AddQepPlatform` por módulo y documentación

6. **Fases A y B por módulo (CA-1, CA-2).** Prueba que manda: `TheRegisteredServicesMatchTheSnapshot`. Cambio: mover los handlers
   y validadores de cada módulo a su `Add<Modulo>Module`, y el núcleo a `PlatformCoreRegistration`; el orquestador los llama en el
   orden de la fase A. Se mueve por grupos de módulos y se corre la foto tras cada grupo. GREEN: la foto no cambia.
   Commit: `refactor(bootstrapper): register module use cases from per-module files`.
7. **Fases C, D y cola (CA-1, CA-2).** Prueba que manda: la misma foto, más `MultiReplicaInventoryTests` (workers) y
   `TheWmsTaskClosedHooksIncludeTheCrossDockAndEndWithTheDependents`. Cambio: mover los adaptadores a `Add<Modulo>ModuleAdapters`
   respetando § 2.1 (cada `Add<Modulo>Infrastructure` sigue como línea del orquestador; `AddLegalParameterCache` justo después
   de Hr; los workers de Shopify después de Siigo y Coordinadora; `QueueDoorbellRegistration` último), y la cola a
   `PlatformCoreRegistration`. Cada dependencia de orden queda con un comentario en el orquestador que dice por qué va ahí.
   GREEN: la foto no cambia y `AddQepPlatform` ya no registra servicios de ningún módulo en su cuerpo (CA-1, revisión visual del
   diff: sólo llamadas).
   Commit: `refactor(bootstrapper): register module adapters from per-module files`.
8. **Documentación (CA-6).** Sin prueba (es texto). Cambio: `CLAUDE.md:247` («su política en `Add<Modulo>ModulePolicies` de
   `src/Bootstrapper/Registration/<Modulo>Registration.cs`»), `README.md` (421, 3316, 5297), `.claude/rules/tenancy-y-servicios.md`
   (paths: `src/Bootstrapper/Registration/AuthorizationRegistration.cs` en lugar del archivo viejo; texto de la línea 26),
   `.claude/rules/soporte-tickets.md:16`, `MultiReplicaInventory.cs:360`, mensajes de `CompositionRootTests.cs:72,255` y los
   comentarios de `src/**` que nombran el archivo como lugar de registro. Verificar con
   `grep -rn QepServiceCollectionExtensions` que lo que queda habla del orquestador.
   Commit: `docs: point registration rules to the per-module files`.
9. **Retirar la foto.** Con todo en verde, borrar `CompositionRootSnapshotTests.cs` y `Snapshots/` (la evidencia de las tareas 1-7
   queda en sus commits y en el cierre). `PermissionPolicyCoverageTests` y `AdvisoryLockNamespaceTests` quedan.
   Commit: `test(bootstrapper): drop the one-off composition root snapshot`.

Fin de bloque: `ArchitectureTests` y `Bootstrapper.UnitTests` completos; revisión final de toda la rama.

Cobertura: CA-1 → 5, 6, 7; CA-2 → 1, 6, 7; CA-3 → 1, 5; CA-4 → 2, 5; CA-5 → 3; CA-6 → 8 y las corridas de `ArchitectureTests`.

Aviso esperado de `.\scripts\test-feature.ps1`: «Requiere autorización del owner» por pruebas nuevas o modificadas en
`tests/ArchitectureTests/` (`PermissionPolicyCoverageTests`, `AdvisoryLockNamespaceTests`, `MultiReplicaInventory.cs`,
`CompositionRootTests.cs`). Según `CLAUDE.md` no frena el merge: se nombra en el cierre. No hay referencias nuevas entre módulos.

## 7. Atajos prohibidos

- **Un `Add<Modulo>()` monolítico que reordena el arranque** porque «el orden no importa»: importa (§ 2.1). Sin aprobación del
  owner, no.
- **Regenerar la foto para que pase.** La foto se toma una sola vez, en la tarea 1, sobre el código sin tocar. Si una tarea la
  pone en rojo, se corrige el orden, no la foto.
- **Una foto que no protege nada:** sin orden dentro de cada tipo, con `Method.Name` de las lambdas (cambia al mover y obliga a
  regenerar), o que sólo cuenta descriptores.
- **«Arreglar» de paso** lo que el movimiento deja ver (un permiso sin política, un registro duplicado, una descripción con
  errata, un lifetime raro, el texto de un `*MemberDirectory`): es cambio de comportamiento. Se anota en el cierre o en una
  tarjeta, no se toca.
- **Mover registros a los `Add<Modulo>Infrastructure` de los módulos** para acortar Bootstrapper: los adaptadores cruzan módulos
  (arquitectura).
- **Reemplazar los ~40 usos de las constantes de lock** por la central en vez del alias, o dejar la lista de valores copiada en
  comentarios de cada candado (vuelve a divergir).
- **Copiar los helpers `AddPermissionRequirement`/`AddAnyPermissionRequirement` en cada archivo** de módulo en vez de uno
  `internal` compartido.
- **Editar los `.cs` con PowerShell** (`Get-Content`/`Set-Content`): los textos de permisos y roles llevan tildes.
- **Hacer `public` lo que hoy es `private`/`internal`** para moverlo: las clases nuevas son `internal static` y el ensamblado ya
  expone lo necesario a sus pruebas.

## 8. Lo que queda al criterio del implementador

- El formato exacto de las líneas de las fotos y cómo se nombra la identidad de cada tipo de instancia, siempre que cumpla § 2.1.
- Cómo se parte el movimiento de las tareas 6 y 7 en grupos intermedios (sin commits intermedios rotos).
- Qué módulos menores no necesitan los cuatro métodos (sólo se crean los que tienen algo) y si un módulo necesita dos llamadas
  de adaptadores porque su parte de la fase D no es contigua.
- El dueño de un registro dudoso (núcleo o módulo), con el criterio de § 2.1: el dueño del tipo de servicio. Si queda en
  `PlatformCoreRegistration`, una línea de comentario dice por qué.
- El texto de los comentarios de orden del orquestador y de la doc de cada constante de `AdvisoryLockNamespaces`.
- El nombre de la variable de entorno del modo de escritura de la foto.
