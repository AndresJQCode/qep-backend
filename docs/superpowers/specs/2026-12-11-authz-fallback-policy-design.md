# Autorización transversal: `FallbackPolicy`, inventario de endpoints anónimos y guarda de `TestSigningKey`: diseño

Tarjeta: <https://trello.com/c/OuubTzqa> · Rama: `fix/authz-fallback-policy` · Base: `develop` `8b8c6a4d0`

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> Título: [backend] Autorización transversal: FallbackPolicy, prueba de endpoints sin autorización y guarda de
> TestSigningKey en Production.
> Origen: revisión del núcleo (Tenancy/Identity/Api), 2026-12-11. Severidad media.
> Qué pasa: 1) No hay `FallbackPolicy` ni una prueba que recorra los endpoints y falle si alguno no tiene
> `RequireAuthorization` o un `AllowAnonymous` deliberado. Hoy un endpoint nuevo sin autorización pasa sin que nada lo
> atrape. 2) `Authentication:TestSigningKey` no tiene guarda que impida usarla en Production.
> Arreglo propuesto: Agregar `FallbackPolicy = RequireAuthenticatedUser`, o una prueba en `tests/ArchitectureTests` que
> enumere `EndpointDataSource` y compare los anónimos contra una lista blanca explícita. Fallar el arranque si
> `TestSigningKey` tiene valor fuera de Development/Testing.
> Nota: la prueba de arquitectura nueva activa el aviso «Requiere autorización del owner» de test-feature.ps1. Según la
> regla vigente no bloquea: se registra en el cierre.
> Prototipo: ninguno. Necesidad: ninguna (tarjeta de revisión).

**Lo verificado en `develop` `8b8c6a4d0`:**

- `AddAuthorization` (`src/Bootstrapper/QepServiceCollectionExtensions.cs:5757`) usa `services.AddAuthorizationBuilder()` y
  registra las políticas de permiso una por una; no llama `SetFallbackPolicy`. Sin política de respaldo, un endpoint sin
  metadatos de autorización es anónimo.
- Hoy **todo** endpoint mapeado declara su autorización. Los anónimos son deliberados y llevan `.AllowAnonymous()` (en el
  endpoint o en su grupo), cada uno con un comentario o spec que dice por qué:
  - `src/Api/Program.cs:335-349`: `MapOpenApi`, `MapScalarApiReference("/scalar/v1")` y `GET /health/live`.
  - `src/Bootstrapper/Health/QepHealthChecks.cs:46-52`: `GET /health/ready` (el kubelet no manda credenciales;
    `k8s/prod-deployment.yaml:77,86,94`).
  - `src/Api/VersionEndpoints.cs:22`: `GET /api/v1/version`.
  - `src/Api/RegistrationEndpoints.cs:25`: `GET /api/v1/auth/registration-policy`.
  - `src/Api/PasswordAuthEndpoints.cs:18-53`: `POST /api/v1/auth/password/register-tenant`, `POST /api/v1/auth/email/verify`,
    `POST /api/v1/auth/password/login`, `POST /api/v1/auth/password/forgot`, `POST /api/v1/auth/password/reset`.
  - `src/Api/InvitationEndpoints.cs:23,31`: `GET /api/v1/invitations/{token}` y
    `POST /api/v1/invitations/{token}/accept-with-password`.
  - `src/Api/WholesaleInvitationEndpoints.cs:41,50,73`: el `GET` de la invitación mayorista, `POST …/email-code` y
    `POST …/session-with-password`.
  - `src/Modules/Integrations/Modules.Integrations.Api/IntegrationsEndpoints.cs:147,156`:
    `POST /api/v1/integrations/shopify/install/start` y `…/install/complete`.
  - Webhooks: `src/Modules/Messaging/Modules.Messaging.Api/WhatsAppWebhookEndpoints.cs:22,29` (`GET` y `POST
    /api/webhooks/whatsapp`), `InstagramWebhookEndpoints.cs:22,29` (`GET` y `POST /api/webhooks/instagram`),
    `src/Modules/Shopify/Modules.Shopify.Api/ShopifyWebhookEndpoints.cs:26` (`POST /api/webhooks/shopify`).
  - Grupos anónimos enteros: `src/Modules/Store/Modules.Store.Api/PublicStoreEndpoints.cs` (grupo
    `/api/v1/public/stores/{host}`, 8 rutas, con `StorefrontKeyFilter`), `src/Modules/Buyers/Modules.Buyers.Api/PublicBuyerEndpoints.cs`
    (grupo `/api/v1/public/stores/{host}/buyer`, 14 rutas, con `StorefrontKeyFilter`; la sesión del comprador la valida el
    handler, no el esquema de ASP.NET) y `src/Modules/Support/Modules.Support.Api/PublicSupportEndpoints.cs` (grupo
    `/api/v1/public/support/{tenantSlug}`, 12 rutas).
- Los endpoints previos a la sesión (`POST /api/v1/auth/session`, `POST /api/v1/auth/register-tenant`, `POST …/session` de
  la invitación mayorista) **no** son anónimos: `RequireGoogleBearerOrDevStub`
  (`src/Bootstrapper/Authentication/QepAuthenticationMode.cs:36`) les pone `RequireAuthorization` en las dos ramas.
- La API externa (`src/Api/ExternalApiEndpoints.cs:27`) usa `RequireAuthorization(policy => …)`: deja metadato
  `AuthorizationPolicy`, **no** `IAuthorizeData`. Una prueba que sólo mire `IAuthorizeData` la vería «sin autorización».
- La política de respaldo de ASP.NET Core también aplica cuando el request **no casa con ningún endpoint** y al endpoint de
  405 que arma el enrutador (no tiene metadatos). Documentación de ASP.NET Core (`fundamentals/routing.md`, «Creating
  routing-integrated middleware»): la política de respaldo aplica a «Endpoints without authorization metadata» y a
  «Requests that don't match an endpoint».
- `Authentication:TestSigningKey` se lee en `QepServiceCollectionExtensions.cs:5730`: con valor, el bearer de Google valida
  con esa clave simétrica en vez del discovery de Google. No hay guarda de entorno: en `Production` con la clave puesta,
  cualquiera que la tenga se emite un id token de Google válido.
- **Las pruebas que fijan la clave corren en `Development` o en `IntegrationTests`, nunca en `Testing`:**
  `IntegrationTests` en `RealAuthenticationApiTests.cs:865`, `PasswordAuthApiHarness.cs:595`,
  `MemberWorkspaceApiHarness.cs:155`, `RequestQueryBudgetTests.cs:284`, `CorsApiTests.cs:319`, `SeedStartupTests.cs:666`,
  `WebTelemetryApiTests.cs:298`; `Development` en `MessagingHubTests.cs:238` (sobre `MessagingApiHarness`, línea 402).
  Ninguna fábrica usa `UseEnvironment("Testing")`. La tarjeta dice «Development/Testing»; gana el código: los entornos
  permitidos son `Development` e `IntegrationTests`.
- La guarda gemela ya existe: `UseDevelopmentStub` fuera de `Development` lanza `InvalidOperationException` en
  `AddAuthentication` (`QepServiceCollectionExtensions.cs:5664`), cubierta por `AuthenticationStubGuardTests`.

**Contrato HTTP (se registra; no pide aprobación, decisión del owner 2026-12-06):**

- **Ningún endpoint mapeado cambia.** Los anónimos siguen anónimos y los protegidos siguen igual.
- **Cambia la respuesta a un request anónimo que no casa con un endpoint:** una ruta inexistente responde `401` en vez de
  `404`, y un método no permitido responde `401` en vez de `405`. Con sesión (o headers del stub) siguen `404` y `405`.
  Tampoco un preflight `OPTIONS` sin CORS configurado (sólo local; en producción lo contesta `UseQepCors` antes de
  autenticar) da ya `405`: da `401`. Ninguna pantalla depende de eso. `platform.request_failures` no graba esos `401`
  anónimos (`RequestFailureCapture.ShouldCapture`, merge `597527a51`).

**Criterios de aceptación:**

1. Con la configuración por defecto, un request anónimo a una ruta que no existe recibe `401`; el mismo request con un
   llamador autenticado sigue recibiendo `404`.
2. Todo endpoint del host real declara su autorización: tiene `IAllowAnonymous`, `IAuthorizeData`, `AuthorizationPolicy` o
   `IAuthorizationRequirementData` en sus metadatos. Un endpoint sin ninguno hace fallar una prueba que nombra método y
   ruta.
3. El conjunto de endpoints anónimos (los que llevan `IAllowAnonymous`) del host real es **exactamente** una lista blanca
   escrita a mano y versionada (método + patrón de ruta + motivo). Un anónimo nuevo sin fila falla, y una fila sin endpoint
   también.
4. Con `Authentication:TestSigningKey` con valor, el host no arranca fuera de `Development` e `IntegrationTests`: lanza
   `InvalidOperationException` cuyo mensaje nombra `Authentication:TestSigningKey` y el entorno.
5. En `Development` e `IntegrationTests` la clave sigue funcionando: las pruebas existentes de auth real arrancan y
   autentican como hoy.
6. Las pruebas existentes que afirmaban el `404`/`405` anónimo se actualizan al `401`, con el motivo en un comentario; no
   se borran ni se debilitan sus otras afirmaciones (las filas de `platform.request_failures` siguen en cero).

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna

## 2. Diseño

Decisión pendiente del owner: ninguna. Qué endpoint es público se deduce del código (todos llevan `AllowAnonymous`
explícito con su motivo); la lista blanca los conserva tal cual, sin quitar ni agregar ninguno.

### D-1. Las dos piezas, no una

Se agregan **las dos**: la política de respaldo y la prueba del inventario. Se cubren cosas distintas:

- La `FallbackPolicy` protege en **runtime**: un endpoint que se olvidó declarar autorización (o que se mapea sólo con
  cierta configuración que la prueba no ve) exige al menos un usuario autenticado en vez de quedar abierto.
- La prueba protege en **revisión**: la política de respaldo sólo exige autenticación, no tenant ni permiso. Un endpoint
  de tenant sin `RequireAuthorization(<permiso>)` seguiría abierto a cualquier usuario de otro tenant. La prueba obliga a
  declarar, y obliga a que todo anónimo nuevo pase por la lista blanca, donde se ve en el diff.

### D-2. `FallbackPolicy` (Bootstrapper)

En `AddAuthorization` (`src/Bootstrapper/QepServiceCollectionExtensions.cs`), sobre el mismo `AddAuthorizationBuilder()`:
`.SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())`, con un comentario que diga por
qué y que el `401` a rutas inexistentes es consecuencia buscada. Sin esquemas explícitos: usa el esquema por defecto de cada
rama (cookie de sesión o stub), igual que `RequireAuthorization()` sin argumentos.

### D-3. Prueba del inventario (Modules.Tenancy.IntegrationTests, no ArchitectureTests)

Archivo nuevo `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/EndpointAuthorizationTests.cs`.

**Por qué ahí y no en `tests/ArchitectureTests`:** los endpoints los mapea `Program.cs`, y `Program.cs` corre las
migraciones bajo el candado de arranque (`RunUnderStartupLockAsync`) antes de que el host exista: construir
`WebApplicationFactory<Program>` exige Postgres (lo dice `VersionApiTests`: «la app corre las migraciones antes de mapear
endpoints, así que hace falta la base»). `ArchitectureTests` no levanta contenedores. Copiar la lista de `Map*` de
`Program.cs` en una prueba sin base dejaría de ver justo lo que se agrega a `Program.cs`. `Modules.Tenancy.IntegrationTests`
es donde ya viven las pruebas transversales de la API (`VersionApiTests`, `ReadinessApiTests`, `CorsApiTests`,
`AuthenticationStubGuardTests`) y usa el pool (`TenancyTestDatabase.RentAsync()`): leer `EndpointDataSource` no toca la base
ni la configuración, así que va con host prestado.

Consecuencia: `tests/ArchitectureTests` **no** cambia y el aviso «Requiere autorización del owner» de
`test-feature.ps1` por esa vía no salta. Si el gate lo da por otra causa, se registra en el cierre (regla 2026-12-06).

Dos pruebas, leyendo `lease.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()`:

- `EveryEndpointDeclaresItsAuthorization`: lista los `"<MÉTODO> <RoutePattern.RawText>"` sin `IAllowAnonymous`,
  `IAuthorizeData`, `AuthorizationPolicy` ni `IAuthorizationRequirementData`; espera la lista vacía, con un mensaje que diga
  qué agregar.
- `AnonymousEndpointsAreExactlyTheAllowList`: el conjunto de `"<MÉTODO> <patrón>"` con `IAllowAnonymous` es igual a
  `AllowList`, un diccionario literal `ruta → motivo` en la misma clase, agrupado por archivo de origen con un comentario
  por grupo. Igualdad de conjuntos ordenados (mismo patrón que `SupportEndpointPoliciesTests`): falla por una fila sobrante
  y por una faltante. Los endpoints sin método (`HttpMethodMetadata` nulo, p. ej. los de Scalar u OpenAPI si así se
  registran) se anotan como `"* <patrón>"`.

### D-4. Prueba de la política de respaldo (Modules.Tenancy.IntegrationTests)

En el mismo archivo, `AnAnonymousRequestToAnUnknownRouteIsUnauthorized`: con host prestado, `POST` anónimo a
`/api/v1/tenants/{guid}/no-existe` → `401`; el mismo `POST` con headers del stub de un usuario (`X-Subject-Id`) → `404`. Es
lo que ve quien llama, y es la consecuencia directa de la política (sin ella, el anónimo da `404`).

### D-5. Guarda de `TestSigningKey` (Bootstrapper)

Al inicio de `AddAuthentication` (`QepServiceCollectionExtensions.cs`), junto a la guarda del stub y **antes** de bifurcar
por stub/real (así falla también si alguien la pone con el stub encendido): si
`!string.IsNullOrEmpty(configuration["Authentication:TestSigningKey"])` (la misma condición que hoy la activa, línea
5731) y el entorno no es `Development` ni `IntegrationTests`, `throw new InvalidOperationException(...)` con la clave y el
entorno en el mensaje. El nombre `IntegrationTests` va como constante pública en `QepAuthenticationMode`
(`IntegrationTestsEnvironment`), con un comentario que diga que es el entorno de las fábricas de auth real
(`RealAuthenticationApiTests`); el comentario de la escotilla (líneas 5725-5729) se actualiza para nombrar la guarda.

`Local` **no** se permite: ninguna fábrica ni perfil fija la clave con ese entorno, y la guarda falla cerrado.

### D-6. Pruebas existentes que cambian de expectativa

Por D-2, tres afirmaciones pasan de `404`/`405` a `401` (criterio 6):

- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/AnonymousRequestFailureNoiseTests.cs:33` (`invented`, `404` →
  `401`) y `:35` (`wrongMethod`, `DELETE /health/live` anónimo, `405` → `401`). El conteo de filas en cero sigue igual: el
  `401` anónimo tampoco se graba. El comentario de la línea 46 se ajusta («401, 401 y 401»).
- `AnonymousRequestFailureNoiseTests.cs:73` (`withHeader`, `404` → `401`).
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/CorsApiTests.cs:258` (`preflight` anónimo sin CORS, `405` →
  `401`); el comentario de las líneas 256-257 se reescribe. Las demás afirmaciones (sin `Access-Control-Allow-*`) siguen.

Las de 405/404 de Quotations (`OrderContractApiTests.cs:173,177`, `QuotationExportApiTests.cs:165`), Siigo
(`SiigoInvoiceApiTests.cs:52`) y WMS (`OperatingProfileApiTests.Save.cs:246`) usan un cliente autenticado: no cambian.

### Alternativas descartadas

- **Sólo `FallbackPolicy` (camino corto de la tarjeta):** no atrapa un endpoint de tenant sin permiso (sólo exige
  autenticación) ni hace visible un anónimo nuevo en el diff.
- **Sólo la prueba:** deja abierto en runtime lo que la prueba no ve (un `Map*` condicionado a configuración).
- **Prueba en `tests/ArchitectureTests` con una copia de los `Map*` de `Program.cs`:** duplica la lista y deja de ver lo que
  se agrega a `Program.cs`; mover los `Map*` a un método de extensión para llamarlo sin base exigiría además replicar los
  servicios que algunos `Map*` resuelven al mapear (SignalR, OpenAPI, `RequireGoogleBearerOrDevStub`): refactor de
  `Program.cs` fuera del alcance.
- **Respaldo que no aplique a rutas inexistentes** (un `IAuthorizationMiddlewareResultHandler` propio o una política que
  mire el endpoint): capa nueva para conservar un `404` anónimo que nadie usa; el `401` además no revela qué rutas existen.
- **Guarda sólo para `Production`:** `Staging` o cualquier otro entorno real quedaría abierto; se permite por lista
  (`Development`, `IntegrationTests`) y se niega el resto.
- **Guarda que sólo loguea:** el stub ya fijó el criterio (ADR 0001): negarse a arrancar expone la mala configuración.

## 3. Código a imitar

- Política de respaldo: el propio `AddAuthorization` (`src/Bootstrapper/QepServiceCollectionExtensions.cs:5757`), que ya
  encadena sobre `AddAuthorizationBuilder()`.
- Prueba del inventario: `tests/Modules/Support/Modules.Support.IntegrationTests/SupportEndpointPoliciesTests.cs` (lee
  `EndpointDataSource` del host, tabla literal, igualdad de conjuntos ordenados) y
  `tests/Modules/Wms/Modules.Wms.UnitTests/SettingsRoutesTests.cs` (lectura de `HttpMethodMetadata` e `IAuthorizeData`).
- Host prestado en Tenancy: cualquier prueba que use `TenancyTestDatabase.RentAsync()` y `lease.Factory` en
  `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/` (p. ej. las de `TenantSettingsApiTests.cs`).
- Guarda de arranque: la del stub en `QepServiceCollectionExtensions.cs:5664-5670`.
- Prueba de la guarda: `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/AuthenticationStubGuardTests.cs` (fábrica sin
  base que espera la `InvalidOperationException` en `factory.Server`).
- Request anónimo vs. autenticado al mismo path: `AnonymousRequestFailureNoiseTests.AnonymousAccessAndRoutingNoiseWritesNoRow`.

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (los entornos permitidos salen de las fábricas, no
  de la tarjeta); «la autoridad es el código».
- `CLAUDE.md` § Reglas duras, «Specs, planes y contratos no piden aprobación»: el cambio `404`/`405` → `401` anónimo se
  registra en el cierre, no bloquea.
- `CLAUDE.md` § Convenciones del backend: «Un permiso nuevo necesita dos mitades» y «Aislamiento de tenant, doble capa» (la
  política de respaldo no reemplaza el permiso por ruta ni la revalidación del handler).
- `CLAUDE.md` § Verificación y § Ejecución de planes: el implementador corre sólo pruebas filtradas por nombre; el gate lo
  corre la sesión que cierra.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición (nada de `Set-Content`); revisar mojibake en
  `git diff --cached`.
- `.claude/rules/pruebas-y-entorno-local.md`: host prestado del pool para lo que no toca configuración ni nada global;
  `Seed__Enabled=false` en esta máquina; lo que active una integración se fija en el harness (la fábrica de la guarda fija
  sus valores como `AuthenticationStubGuardTests`).
- `.claude/rules/tenancy-y-servicios.md`: la API externa fija su esquema en el grupo de `ExternalApiEndpoints`; la prueba
  la cuenta como declarada por su `AuthorizationPolicy`.
- `.claude/rules/build-y-despliegue.md` (carga con `src/Api/Program.cs` y `tests/ArchitectureTests/**`): este cambio no
  toca `Program.cs` ni `ArchitectureTests`.

## 5. Archivos

- `src/Bootstrapper/QepServiceCollectionExtensions.cs` — `SetFallbackPolicy` en `AddAuthorization`; guarda de
  `TestSigningKey` al inicio de `AddAuthentication`; comentario de la escotilla actualizado.
- `src/Bootstrapper/Authentication/QepAuthenticationMode.cs` — constante `IntegrationTestsEnvironment`.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/EndpointAuthorizationTests.cs` (nuevo) — inventario de
  autorización, lista blanca de anónimos y `401` anónimo a ruta inexistente.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TestSigningKeyGuardTests.cs` (nuevo) — la guarda falla fuera de
  `Development`/`IntegrationTests`.
- `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/AnonymousRequestFailureNoiseTests.cs` — expectativas `401` en
  las líneas 33, 35 y 73, y su comentario.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/CorsApiTests.cs` — expectativa `401` del preflight sin CORS y su
  comentario.
- `README.md` — fila `Authentication:TestSigningKey` en la tabla de configuración (junto a `UseDevelopmentStub`): sólo
  pruebas; con valor fuera de `Development`/`IntegrationTests` aborta el arranque.
- `.claude/rules/pruebas-y-entorno-local.md` — una línea: un endpoint anónimo nuevo va con fila y motivo en
  `EndpointAuthorizationTests.AllowList`, y la política de respaldo responde `401` a rutas inexistentes anónimas.

## 6. Pasos

Un solo bloque, un implementador (cuatro tareas chicas sobre los mismos archivos de Bootstrapper). Cada paso, su commit.

1. **Inventario de autorización (criterios 2 y 3).** RED: escribir `EndpointAuthorizationTests` con
   `EveryEndpointDeclaresItsAuthorization` (afirma que la lista de endpoints sin metadato de autorización está vacía) y
   `AnonymousEndpointsAreExactlyTheAllowList` (afirma igualdad con `AllowList`) con `AllowList` **vacía**. Correr filtrado
   (`--filter "FullyQualifiedName~EndpointAuthorizationTests.AnonymousEndpointsAreExactlyTheAllowList"`): el RED muestra los
   anónimos reales. GREEN: escribir a mano cada fila de `AllowList` con su motivo, **comprobando cada una contra el
   inventario de la sección 1** (archivo y línea); un anónimo que no esté en ese inventario no se agrega: se detiene y se
   reporta. Se espera que `EveryEndpointDeclaresItsAuthorization` pase desde el principio (hoy todo declara); si no pasa,
   no se marca nada `AllowAnonymous`: se reporta el endpoint. Commit `test(api): pin the anonymous endpoints and require
   declared authorization`.
2. **Política de respaldo (criterios 1 y 6).** RED: `AnAnonymousRequestToAnUnknownRouteIsUnauthorized` (anónimo → `401`,
   autenticado → `404`); falla con `404` en el anónimo. GREEN: `SetFallbackPolicy` en `AddAuthorization`. Luego actualizar
   las expectativas de D-6 y correr filtrado
   `AnonymousRequestFailureNoiseTests` (las dos por nombre) y `CorsApiTests.WithoutConfiguredOriginsThereIsNoCors`: verdes.
   Correr también `EndpointAuthorizationTests` por nombre: siguen verdes. Commit `fix(api): require an authenticated user
   when an endpoint declares no authorization`.
3. **Guarda de `TestSigningKey` (criterios 4 y 5).** RED: `TestSigningKeyGuardTests` con un `[Theory]`
   `TheTestSigningKeyCannotStartOutsideTheTestEnvironments` sobre `Production`, `Staging` y `Local`: fábrica sin base que
   fija la clave (y los valores que fija `AuthenticationStubGuardTests` para no tropezar antes con otra guarda), espera
   `InvalidOperationException` en `factory.Server` con `Authentication:TestSigningKey` y el nombre del entorno en el mensaje.
   Falla porque el host arranca (o tropieza con otra excepción: el RED debe mostrar que no es la de la guarda). GREEN: la
   guarda y la constante. Regresión del criterio 5, filtradas por nombre:
   `RealAuthenticationApiTests.SessionCookieAuthenticatesOrdinaryEndpointsWithoutTheBearerToken` (`IntegrationTests`) y
   `MessagingHubTests.TheHubAcceptsAWebSocketWithoutNegotiate` (`Development`). Commit `fix(auth): refuse to start with a
   test signing key outside development and integration tests`.
4. **Documentación.** Fila del README y línea de la regla (sección 5). Commit `docs: document the fallback policy and the
   test signing key guard`.

El implementador no corre el gate ni clases completas de integración. Las corridas usan `$env:Seed__Enabled = "false"` y el
motor Kiri (`-e DOCKER_HOST=npipe://./pipe/kiri`).

## 7. Atajos prohibidos

- **Lista blanca que se genera sola:** copiar en bloque la salida del RED, armarla por reflexión o por prefijo
  (`StartsWith("/api/v1/public")`, `"/api/webhooks/*"`). Cada fila es literal, con motivo, y se coteja con el inventario de
  la sección 1; un prefijo aceptaría en silencio el próximo anónimo de ese grupo.
- **Marcar `AllowAnonymous` en masa** (o en un grupo) para que `EveryEndpointDeclaresItsAuthorization` pase. Un endpoint sin
  declaración se reporta; si lo hay, la decisión es de su módulo.
- **Exceptuar endpoints en la prueba** (filtrar por ruta, saltarse los de framework, ignorar los que no tienen método) para
  que pase. Los de OpenAPI, Scalar y health también van en la lista.
- **Mirar sólo `IAuthorizeData`:** dejaría a la API externa como «sin autorización» y empujaría a cambiar su política.
- **Debilitar las pruebas existentes:** borrar las afirmaciones de status de `AnonymousRequestFailureNoiseTests` o de
  `CorsApiTests`, o cambiarlas a `Assert.Contains(..., [404, 401])`. Pasan a `401` con su motivo.
- **Guarda que sólo loguea o avisa,** o que sólo mira `IsProduction()`.
- **Permitir `Testing` o `Local`** porque la tarjeta los nombra o porque «suena a prueba»: ninguna fábrica los usa con la
  clave.
- **Prueba de la guarda acoplada:** afirmar el contenido de `AuthorizationOptions.FallbackPolicy` en vez del `401` que ve
  quien llama, o simular el `IHostEnvironment` en vez de arrancar la fábrica con su entorno.
- **Mover la prueba a `ArchitectureTests` con una copia de los `Map*`** o refactorizar `Program.cs` para eso.

## 8. Lo que queda al criterio del implementador

- El texto exacto de los mensajes de las excepciones y de las pruebas (en inglés, como la guarda del stub; deben nombrar la
  clave y el entorno).
- La forma de la clave del diccionario (`"POST /api/webhooks/whatsapp"`) y cómo se anotan los endpoints sin método.
- Si la regla de `.claude/rules/` va en `pruebas-y-entorno-local.md` o en `tenancy-y-servicios.md`, mientras quede en un
  archivo cuyos `paths` cargan al tocar `src/Api/**` o `tests/**`.
- El nombre exacto de las pruebas nuevas, siempre que diga qué pasa y no cómo.
- Si `EndpointAuthorizationTests` y la prueba del `401` comparten un préstamo o piden uno cada una.
