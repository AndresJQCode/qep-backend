# Deuda del envío y la aprobación pública de la cotización de proyecto (pendientes de la revisión de 497)

Tarjeta 519 — `[backend] Deuda: envío y aprobación pública de cotización de proyecto (revisión de 497)`
(https://trello.com/c/JbrkTSqR). Viene de https://trello.com/c/5IKp5tWO (merge `389556065`; spec
`2026-12-15-proyectos-cotizacion-enviar-design.md`). Rama `feature/project-approval-link-debt`, desde `develop` `389556065`.

## 1. Qué y por qué

Pendientes de la tarjeta, tal cual:

1. Token del enlace de aprobación en el fragmento (`#token=`) y no en el query string, para que no quede en logs de acceso del
   servidor de la SPA — `src/Modules/Notifications/Modules.Notifications.Application/AccountLinks.cs:361`. Cambia el contrato del
   enlace (la SPA lo lee de ahí; la pantalla pública aún no está construida: tarjeta frontend https://trello.com/c/VCP01XEi).
2. Reunir los prefijos de páginas públicas (Soporte, proyectos, comprador) en un solo punto — `BuyerNoStoreMiddleware.cs`,
   `RequestFailureCapture.cs`, `ExternalRateLimitRejection.cs`.
3. `ProjectPublicResolver` repite los límites del slug (3 y 63) de `Tenant.ValidateSlug`: exponer las constantes desde Tenancy.
4. Prueba `QuotationLifecycleEventsApiTests.ASendWhoseSaveFailsLeavesNoEventAndTheQuotationInDraft` espera `quotation.send.failed`
   y recibe `quotation.send.unrecorded` (el filtro del gate no la incluye).

Correcciones contra el código (gana el código):

- `AccountLinks.cs` tiene 60 líneas: el enlace está en `ProjectQuotationApproval`, líneas 36-37, no en la 361.
- `Tenancy` **ya expone** los límites del slug: `TenantSlugs.MinLength = 3` y `TenantSlugs.MaxLength = 63` en
  `src/Modules/Tenancy/Modules.Tenancy.Application/ITenantSlugSuggestions.cs`. Lo que falta es que sean **la** fuente: `Tenant.ValidateSlug`
  (Domain) usa los literales `3` y `63`, `TenancyDbContext` usa `HasMaxLength(63)` dos veces, y `SupportPublicResolver` tiene la misma
  copia que `ProjectPublicResolver` (los dos con `private const int SlugMinLength = 3; SlugMaxLength = 63`).
- Pendiente 4: **la prueba está mal, el código está bien** (ver D-4).

Criterios de aceptación:

- **CA-1.** El enlace del correo lleva el token en el fragmento (`{App}/cotizacion/{slug}#token=…`), sin `?token=`, y la SPA lo lee
  de ahí (contrato publicado en la tarjeta frontend https://trello.com/c/VCP01XEi).
- **CA-2.** Una sola fuente de prefijos de páginas públicas, usada por los tres puntos (`BuyerNoStoreMiddleware`,
  `RequestFailureCapture`, `ExternalRateLimitRejection`), sin cambiar qué recibe cada ruta.
- **CA-3.** Los límites del slug salen de Tenancy: ni `ProjectPublicResolver` ni `SupportPublicResolver` ni `Tenant.ValidateSlug` ni el
  mapeo de `TenancyDbContext` repiten `3` o `63`.
- **CA-4.** `ASendWhoseSaveFailsLeavesNoEventAndTheQuotationInDraft` queda en verde, afirmando el contrato vigente
  (`quotation.send.unrecorded`).

Prototipo: ninguno

Necesidad: https://trello.com/c/UvP1xZpE

Evidencia: ninguna

Motivo: ningún endpoint ni cuerpo HTTP cambia. El contrato que cambia es la forma del enlace del correo, y ese enlace lleva el token:
por la regla de la 497 (§1 de su spec, «ninguna evidencia guarda el correo enviado») no puede ir a un `.json` de evidencia. Lo amarran
las pruebas de §6.

**Cambio de contrato (declarado, sin aprobación: `CLAUDE.md`, 2026-12-06).** El enlace del correo pasa de
`{Notifications:AppBaseUrl}/cotizacion/{tenantSlug}?token={token}` a `{Notifications:AppBaseUrl}/cotizacion/{tenantSlug}#token={token}`.
Las rutas públicas (`POST /api/v1/public/projects/{tenantSlug}/quotation/lookup` y `/approve`) **no cambian**: el token sigue viajando
en el cuerpo. Lo consume sólo la SPA, cuya pantalla aún no existe (VCP01XEi en «Por hacer»): no hay cliente que romper.

## 2. Diseño

Nada cambia lo que se ve, ni crea endpoint, permiso, tabla o migración. Términos del glosario: **Enlace de aprobación**
(`ProjectApprovalLink`), **Cotización de proyecto**, **Espacio de trabajo** (`Tenant`; su slug), **comprador**.

### D-1. El token en el fragmento (Notifications, Application)

- `AccountLinks.ProjectQuotationApproval(appBaseUrl, tenantSlug, token)` devuelve
  `$"{Trim(appBaseUrl)}/cotizacion/{Uri.EscapeDataString(tenantSlug)}#token={Uri.EscapeDataString(token)}"`. Misma firma: el puerto
  `IProjectApprovalUrls` y su adaptador `ProjectApprovalUrls` (Bootstrapper) no cambian; `new Uri(...)` conserva el fragmento y
  `ProjectQuotationEmailTemplate` lo escribe con `Uri.AbsoluteUri` (sin tocar la plantilla).
- **Por qué el fragmento:** el navegador nunca manda el fragmento al servidor (ni en la petición de la página ni en `Referer`), así que
  el token no queda en el access log del servidor que sirve la SPA, de la CDN ni de un proxy. Con `?token=` sí queda.
- **Contrato para la SPA** (va a VCP01XEi al cerrar): la página `/cotizacion/:slug` lee `location.hash`, toma `token` con
  `URLSearchParams(location.hash.slice(1))`, lo quita de la barra con `history.replaceState` (para que no quede en el historial ni en
  una captura) y lo manda en el cuerpo de `lookup`/`approve` como hasta hoy. Sin `token` en el hash, la pantalla muestra lo mismo que un
  404 `quotation.approval.not_found`. Sigue valiendo `Referrer-Policy: no-referrer` y nada de analítica con la URL.
- Docs al día: el comentario XML de `AccountLinks.ProjectQuotationApproval`, `IProjectApprovalUrls`, `ProjectQuotationEmailTemplate`
  y `PublicProjectQuotationEndpoints` (todos dicen `?token=…`), la viñeta del enlace en `.claude/rules/quotations-pos-catalog.md` y
  `README.md` (línea ~7068).

Alternativas descartadas:

- **Dejar `?token=` y pedir a la SPA `Referrer-Policy: no-referrer`** (lo que hace la encuesta de Soporte): tapa el `Referer`, pero no el
  access log del servidor de la SPA, que es lo que pide la tarjeta.
- **Token en la ruta (`/cotizacion/{slug}/{token}`):** peor; la ruta va a todo log.
- **Llevar también la encuesta de Soporte (`/calificar?token=`) al fragmento:** misma debilidad, pero vive en otra página (el sitio
  público de Soporte, no la SPA) y no es de esta tarjeta. Queda nombrado en el comentario de cierre como deuda posible; no se toca.

### D-2. Una sola fuente de prefijos de páginas públicas (Bootstrapper)

Hoy los tres puntos repiten `SupportPublicPaths.IsSupportPublic(path) || ProjectPublicPaths.IsProjectPublic(path)`, y el
comprador vive escondido en `BuyerNoStoreMiddleware.IsBuyerPath`. Una página pública nueva obliga a tocar tres archivos, y olvidar uno
deja sin `no-store`, sin `Retry-After` o con filas de ruido.

- Clase estática nueva `PublicPagePaths` en `src/Bootstrapper/PublicPagePaths.cs`, calco de `SupportPublicPaths` / `StorefrontPaths`
  (ordinal, con la barra final):
  - `IsTenantPublicPage(PathString path)`: las páginas públicas por slug del **Espacio de trabajo**, anónimas y sin clave de tienda: el
    formulario de Soporte y la cotización de proyecto. Una lista privada con `SupportPublicPaths.Prefix` y `ProjectPublicPaths.Prefix`:
    la próxima página es una línea aquí.
  - `IsBuyer(PathString path)`: las rutas del **comprador** (`/api/v1/public/stores/{host}/buyer` y `/buyer/…`). Se **mueve** tal cual
    desde `BuyerNoStoreMiddleware.IsBuyerPath`; el middleware deja de tener su propia regla.
- Los tres puntos usan sólo `PublicPagePaths` para esas páginas (cada uno conserva lo suyo de la tienda y de la API externa):
  - `BuyerNoStoreMiddleware`: `no-store` si `PublicPagePaths.IsBuyer(path) || PublicPagePaths.IsTenantPublicPage(path)`.
  - `ExternalRateLimitRejection`: `Retry-After` pelado si `StorefrontPaths.IsStorefront(path) || PublicPagePaths.IsTenantPublicPage(path)`.
  - `RequestFailureCapture.ShouldCapture`: las dos cláusulas de 429 (Soporte y proyectos) quedan en una:
    `!(PublicPagePaths.IsTenantPublicPage(path) && statusCode is 429)`. La de la tienda (401 y 429) sigue igual.
- **Qué no entra:** `RequireCsrfHeaderMiddleware` sigue con `SupportPublicPaths.IsSupportPublic` a secas. La excepción de CSRF es
  **sólo** de Soporte (su página es otro sitio); la cotización de proyecto conserva la defensa (D-6 de la 497). Usar el agregado ahí
  abriría CSRF para proyectos. `SupportPublicPaths` y `ProjectPublicPaths` siguen existiendo: cada uno está atado a su grupo por
  `SupportPublicPathsTests` / `ProjectPublicPathsTests`.
- Comentarios XML al día en `SupportPublicPaths`, `ProjectPublicPaths` y `BuyerNoStoreMiddleware` (dicen a quién sirve cada prefijo).

Alternativas descartadas:

- **Un solo predicado `IsPublicPage` que junte tienda, comprador, Soporte y proyectos:** los tres puntos no tratan igual a la tienda y al
  comprador (`no-store` es sólo del comprador; el `Retry-After` es de toda la tienda; el 401 de la tienda es ruido y el de Soporte ya lo
  cubre `IsAnonymousNoise`), así que un predicado único cambiaría comportamiento.
- **Predicados por política (`NeedsNoStore`, `AnswersBareRetryAfter`…) en `PublicPagePaths`:** mete en la clase de rutas la decisión de
  cada consumidor; la regla de cada punto tiene que seguir leyéndose en su archivo.
- **Renombrar `BuyerNoStoreMiddleware` a algo general:** toca `Program.cs`, `README.md`, `.claude/rules/buyers-store.md` y comentarios
  de tres módulos sin cambiar nada de lo que hace. Fuera de esta tarjeta.
- **Camino corto: dejar los tres `||` y sólo comentar «si agregas una página, toca los tres»:** deja la duplicación que la tarjeta pide
  quitar (`atajos.md`: duplicar en vez de extraer).

### D-3. Los límites del slug salen de Tenancy (Tenancy Domain y Application; Quotations y Support Application)

- `Tenant` (Domain) expone `public const int SlugMinLength = 3;` y `public const int SlugMaxLength = 63;`, y `ValidateSlug` los usa
  (también en el mensaje). Es el dueño de la regla, como `StoreSlug.MinLength`/`MaxLength` en `Modules.Store.Domain`.
- `TenantSlugs.MinLength`/`MaxLength` (Application, ya públicos y ya usados) pasan a ser `= Tenant.SlugMinLength`/`Tenant.SlugMaxLength`:
  una sola fuente, sin romper a sus llamadores.
- `TenancyDbContext` usa `Tenant.SlugMaxLength` en los dos `HasMaxLength(63)` (`slug` del tenant y de la fila de borrado). Mismo valor:
  el modelo no cambia y no hay migración (`TenancyDbContextMappingTests.TheModelHasNoChangesPendingAMigration` sigue verde).
- `ProjectPublicResolver` y `SupportPublicResolver` borran sus constantes privadas y usan `TenantSlugs.MinLength`/`MaxLength` (los dos
  Application ya referencian `Modules.Tenancy.Application`). Comentarios «los límites de `Tenant.ValidateSlug`» al día.
- **Alcance:** la tarjeta nombra sólo el resolver de proyectos; el de Soporte es la misma copia y queda en esta tarjeta (dejarla sería el
  atajo de copiar en vez de reutilizar). Se declara en el comentario de cierre.

Alternativas descartadas:

- **Que los resolvers lean `Tenant.SlugMinLength` del Domain directamente:** funciona (ya leen `TenantStatus`), pero `TenantSlugs` es la
  superficie de Application que otros módulos ya consumen para las reglas de forma del slug; una sola puerta.
- **Dejar `TenantSlugs` con sus literales y sumar constantes en `Tenant`:** dos fuentes de lo mismo.
- **Mover los límites a `BuildingBlocks`:** pieza compartida nueva para una regla que es de Tenancy.

### D-4. La prueba que espera `quotation.send.failed` está mal; el código está bien (Quotations, pruebas de integración)

Lo que dice la historia:

- `SendQuotationHandler` (`SendQuotation.cs:216-304`): con `delivered = true` (el proveedor ya aceptó el WhatsApp), toda falla del
  guardado responde `quotation.send.unrecorded` con la original como `InnerException`; `quotation.send.failed` es sólo para lo que falla
  **antes** de que el mensaje salga.
- Ese cambio es el **CA4 del spec `2026-12-11-quotations-worker-robustness-design.md`** (línea 33: «`quotation.send.unrecorded` /
  `order.send.unrecorded` … nunca `*.send.failed`»), commit `e8f8a2cc9` (2026-12-11, «After WhatsApp accepts the message … answers
  quotation.send.unrecorded instead of quotation.send.failed»). Ese commit actualizó las unitarias
  (`SendQuotationHandlerTests.AFailureToSaveAfterTheMessageLeftIsUnrecorded`) pero **no** esta prueba de integración, escrita para el
  spec 2026-10-13 §7 (anterior). La regla vigente lo dice igual: `.claude/rules/quotations-pos-catalog.md`, líneas 31-32.
- En la prueba, `SaveFailure.FailWhenSaving = Sent` hace fallar el guardado del `sent.v1`, que corre **después** de
  `whatsAppSender.SendQuotationAsync`: el mensaje ya salió, así que `unrecorded` es lo correcto. Decir `failed` haría reenviar y el
  cliente recibiría dos.

Decisión: se corrige la **prueba**. Sigue afirmando lo que su nombre promete (sin evento, cotización en `Draft`, porque el guardado se
descartó) y cambia el código esperado a `quotation.send.unrecorded`. Suma una aserción de lo que el CA4 garantiza además: la línea de
tiempo termina en `SendFailed` (la anota `IQuotationSendFailureLog` fuera de la transacción). El comentario de la prueba cita el CA4 de
2026-12-11. El nombre no cambia.

No se corrió la prueba al escribir este spec: había un `testhost` vivo (otra sesión) y la regla del workspace prohíbe dos corridas de
integración a la vez. La conclusión sale del código, del commit y de las unitarias que ya afirman `unrecorded`.

Alternativa descartada: **cambiar el código para que vuelva a `send.failed`** — revierte una decisión escrita (CA4 de 2026-12-11) y la
regla del repo, y reabre el doble envío al cliente.

## 3. Código a imitar

| Pieza | Imitar |
| --- | --- |
| Enlace con el token en el fragmento | `src/Modules/Notifications/Modules.Notifications.Application/AccountLinks.cs` (`WholesaleInvitation`: escapado y armado del enlace) |
| `PublicPagePaths` | `src/Bootstrapper/SupportPublicPaths.cs` y `src/Bootstrapper/StorefrontPaths.cs` |
| `PublicPagePathsTests` | `tests/Bootstrapper/Bootstrapper.UnitTests/SupportPublicPathsTests.cs` (casi-aciertos con `[Theory]`) |
| Caracterización del log de fallas | `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/RequestFailureCaptureTests.cs` (casos de `/api/v1/public/stores/…`, líneas 120-131) |
| Constantes del slug en el Domain | `src/Modules/Store/Modules.Store.Domain/StoreSlug.cs` (`MinLength`/`MaxLength`) |
| Prueba de los límites del slug | `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantTests.cs` (`EnsureValidRegistrationThrowsTheSameCodesAsCreate`) |
| Prueba de la falla tras el envío | `tests/Modules/Quotations/Modules.Quotations.UnitTests/SendQuotationHandlerTests.cs` (`AFailureToSaveAfterTheMessageLeftIsUnrecorded`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con RED y GREEN literales; «la autoridad es el código» (correcciones de §1); un contrato que cambia se declara y no
  bloquea (2026-12-06); `.cs` sólo con la herramienta de edición; `dotnet build` sin pipe; integración filtrada por nombre y nunca dos
  corridas a la vez; commits con `Session:` y `Co-Authored-By:`; un trabajo que cruza repos lleva su tarjeta al otro repo.
- `.claude/rules/quotations-pos-catalog.md`: viñeta del enlace de aprobación (dónde viaja el token; se actualiza) y la de
  `delivered` → `quotation.send.unrecorded` (líneas 31-32; manda en D-4).
- `.claude/rules/soporte-formulario-publico.md`: la excepción de CSRF es sólo del formulario de Soporte; el tenant sale del slug.
- `.claude/rules/buyers-store.md` (línea 25): todo `/buyer/*` responde `no-store` por `BuyerNoStoreMiddleware`, antes del limitador.
- `.claude/rules/tenancy-y-servicios.md`: las reglas del tenant se leen de Tenancy.
- `.claude/rules/pruebas-y-entorno-local.md`: harness compartido y Kiri (`-e DOCKER_HOST=npipe://./pipe/kiri` en una corrida a mano).
- `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.36.0/docs/atajos.md`: duplicación y pruebas que no protegen.

## 5. Archivos

Crear:

| Archivo | Responsabilidad |
| --- | --- |
| `src/Bootstrapper/PublicPagePaths.cs` | Única fuente de las páginas públicas por slug (Soporte, proyectos) y de las rutas del comprador. |
| `tests/Bootstrapper/Bootstrapper.UnitTests/PublicPagePathsTests.cs` | Qué rutas son página pública por slug y cuáles del comprador, con casi-aciertos. |

Modificar:

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Notifications/Modules.Notifications.Application/AccountLinks.cs` | `ProjectQuotationApproval` con `#token=`; comentario al día. |
| `src/Modules/Notifications/Modules.Notifications.Application/ProjectQuotationEmailTemplate.cs` | Sólo el comentario XML (`#token=…`). |
| `src/Modules/Quotations/Modules.Quotations.Application/IProjectApprovalUrls.cs` | Sólo el comentario XML. |
| `src/Modules/Quotations/Modules.Quotations.Api/PublicProjectQuotationEndpoints.cs` | Sólo el comentario XML. |
| `tests/Modules/Notifications/Modules.Notifications.UnitTests/ProjectQuotationEmailTemplateTests.cs` | Enlace esperado con `#token=`; el correo conserva el fragmento. |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/SendProjectQuotationApiTests.cs` | `TokenInLink` y la aserción del enlace leen `#token=` y nunca `?token=`. |
| `src/Bootstrapper/BuyerNoStoreMiddleware.cs` | Usa `PublicPagePaths`; pierde `IsBuyerPath`. |
| `src/Api/ExternalRateLimitRejection.cs` | Usa `PublicPagePaths.IsTenantPublicPage`. |
| `src/Api/RequestFailureCapture.cs` | Una cláusula de 429 con `PublicPagePaths.IsTenantPublicPage`. |
| `src/Bootstrapper/SupportPublicPaths.cs`, `src/Bootstrapper/ProjectPublicPaths.cs` | Comentarios XML: los consumidores pasan por `PublicPagePaths` (CSRF sigue en `SupportPublicPaths`). |
| `tests/Modules/Messaging/Modules.Messaging.IntegrationTests/RequestFailureCaptureTests.cs` | Caracterización: el 429 de Soporte y de proyectos no deja fila; su 422 sí. |
| `src/Modules/Tenancy/Modules.Tenancy.Domain/Tenant.cs` | `SlugMinLength`/`SlugMaxLength`; `ValidateSlug` los usa. |
| `src/Modules/Tenancy/Modules.Tenancy.Application/ITenantSlugSuggestions.cs` | `TenantSlugs.MinLength`/`MaxLength` = las de `Tenant`. |
| `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenancyDbContext.cs` | Los dos `HasMaxLength` con `Tenant.SlugMaxLength`. |
| `src/Modules/Quotations/Modules.Quotations.Application/ProjectPublicResolver.cs` | Sin constantes propias: `TenantSlugs`. |
| `src/Modules/Support/Modules.Support.Application/Public/SupportPublicResolver.cs` | Sin constantes propias: `TenantSlugs`. |
| `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantTests.cs` | Bordes del slug (2, 3, 63, 64) y que las constantes valen 3 y 63. |
| `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationLifecycleEventsApiTests.cs` | `ASendWhoseSaveFailsLeavesNoEventAndTheQuotationInDraft` espera `unrecorded` y `SendFailed` en la línea de tiempo. |
| `.claude/rules/quotations-pos-catalog.md` | Viñeta del enlace: el token va en el fragmento del correo, con el nombre de la prueba. |
| `README.md` | El enlace del correo (~línea 7068) con `#token=…` y por qué. |

`docs/estado.md` y su registro **no** se tocan en la rama (se actualizan en `develop` al mergear).

## 6. Pasos

Un bloque, un implementador, un commit por paso. RED de compilación con la salida del build; la integración filtrada por nombre
(`--filter "FullyQualifiedName~<prueba>"`, `-e DOCKER_HOST=npipe://./pipe/kiri`), y antes de cada corrida
`Get-Process testhost -ErrorAction SilentlyContinue`: si hay otra corrida viva, se espera.

1. **CA-1 — el token en el fragmento.** Primero:
   - `ProjectQuotationEmailTemplateTests.TheLinkOfTheApprovalIsBuiltEscapedFromTheAppBaseUrl`: espera
     `http://localhost:3002/cotizacion/acme#token=a%2Bb` y `https://app.example.com/cotizacion/a%2Fb#token=abc_DEF-123`, y que el enlace no
     contenga `?`.
   - `ProjectQuotationEmailTemplateTests.TheEmailCarriesTheEscapedLinkAndTutea`: con `ApprovalUrl` =
     `https://app.example.com/cotizacion/acme#token=abc_DEF-123`, el HTML trae ese `href` con el fragmento intacto y el texto plano también.
   - `SendProjectQuotationApiTests.SendingEmailsALinkThatOpensTheSentVersion`: `TokenInLink` busca `/cotizacion/{slug}#token=<43>`; el
     cuerpo del correo contiene `{AppBaseUrl}/cotizacion/{slug}#token={token}` y **no** contiene `?token=`; ese token sigue abriendo
     `lookup` (200 `Open`).

   RED: la unitaria del enlace falla por valor (`?token=` contra `#token=`) y la de integración no encuentra el token. Cambio:
   `AccountLinks.ProjectQuotationApproval` y los comentarios de D-1. GREEN: esas tres y, filtradas por nombre,
   `ResendingChangesTheLinkAndClosesTheOldOne`, `ARejectedEmailGoesBackRevokesTheLinkAndCanBeRetried` y `TheTokenIsNowhereButInTheEmail`
   (las que sacan el token del correo). Commit `fix(notifications): carry the project approval token in the link fragment`.

2. **CA-2 — una sola fuente de prefijos públicos.** Primero:
   - `PublicPagePathsTests.TheTenantPublicPagesAreSupportAndProjects` (`[Theory]`): `/api/v1/public/support/mi-empresa/form` y
     `/api/v1/public/projects/mi-empresa/quotation/lookup` → `true`; `/api/v1/public/stores/x/buyer/session`,
     `/api/v1/public/supportx/…`, `/api/v1/public/projectsx/…`, `/API/v1/public/projects/…` y `/api/v1/tenants/x/projects/quotations` →
     `false`.
   - `PublicPagePathsTests.TheBuyerRoutesAreTheStorefrontBuyerOnes` (`[Theory]`): `/api/v1/public/stores/acme/buyer` y
     `/api/v1/public/stores/acme/buyer/orders` → `true`; `/api/v1/public/stores/acme/buyers`, `/api/v1/public/stores/acme/orders`,
     `/api/v1/public/stores/buyer` y `/api/v1/public/support/acme/form` → `false`.
   - `RequestFailureCaptureTests.ThePublicPagesKeepNoRowForTheir429` (`[Theory]`, caracterización): `POST` anónimo con 429 a
     `/api/v1/public/support/x/form` y a `/api/v1/public/projects/x/quotation/approve` → `false`; con 422 → `true`. Se escribe y corre
     **verde contra el código actual**: es la red del refactor.

   RED: `PublicPagePaths` no existe (no compila). Cambio: `PublicPagePaths` (con `IsBuyer` movido), y los tres puntos usándolo (D-2);
   `RequireCsrfHeaderMiddleware` **no** se toca. GREEN: las tres; `SupportPublicPathsTests` y `ProjectPublicPathsTests`; y, filtradas por
   nombre, las que ya miran los efectos: `PublicProjectApprovalApiTests.TheLimiterAnswers429PerIp` (`Retry-After` y `no-store` del 429),
   `TheLookupCarriesOnlyTheClientView` (`no-store`), `ThePublicRoutesNeedNoSessionAndIgnoreTheCookieWithRealAuth` (CSRF sigue puesto) y
   las de `BuyerRegistrationApiTests` que afirman `no-store` en 400, 413 y 429. Commit
   `refactor(bootstrapper): one source for the public page paths`.

3. **CA-3 — los límites del slug salen de Tenancy.** Primero:
   - `TenantTests.TheSlugLimitsAreThreeAndSixtyThree`: `Tenant.SlugMinLength == 3`, `Tenant.SlugMaxLength == 63`,
     `TenantSlugs.MinLength == 3`, `TenantSlugs.MaxLength == 63` (literales: el valor sale del contrato del slug, no del código).
   - `TenantTests.TheSlugIsValidatedAtItsLimits` (`[Theory]`): con `Tenant.EnsureValidRegistration(slug, "Acme", "es-CO", "America/Bogota",
     "dd/MM/yyyy")`, `"ab"` y 64 `a` → `tenancy.slug.invalid`; `"abc"` y 63 `a` → sin excepción.

   RED: `Tenant.SlugMinLength` no existe (no compila). Cambio: constantes en `Tenant` y `ValidateSlug` con ellas; `TenantSlugs` las
   reexpone; `TenancyDbContext` con `Tenant.SlugMaxLength`; los dos resolvers con `TenantSlugs`. GREEN: esas dos;
   `TenancyDbContextMappingTests.TheModelHasNoChangesPendingAMigration` (ningún archivo nuevo en `Migrations/`); `TenantSlugsTests`; y,
   filtradas por nombre, `PublicProjectApprovalApiTests.EveryUnknownTokenIsTheSame404` y la prueba de Soporte del slug inexistente
   (`SupportPublicSurveyApiTests.AnUnknownOrMalformedTokenIs404WithTheSameBody` o la de formulario que use un slug desconocido). Commit
   `refactor(tenancy): expose the slug limits and read them in the public resolvers`.

4. **CA-4 — la prueba de la falla tras el envío.** Primero, comprobar el RED tal cual está: corre filtrada
   `ASendWhoseSaveFailsLeavesNoEventAndTheQuotationInDraft` y deja la salida literal (espera `quotation.send.failed`, recibe
   `quotation.send.unrecorded`). Cambio, sólo en la prueba: espera `quotation.send.unrecorded`; sigue afirmando sin `sent.v1` en el outbox
   y la cotización en `Draft`; suma que la línea de tiempo termina en `SendFailed`; el comentario cita el CA4 del spec 2026-12-11 y deja
   de decir que el handler envuelve en `send.failed`. El esperado sale de ese spec y de la regla, no de la salida de la corrida. GREEN: la
   prueba filtrada por nombre, y la clase `QuotationLifecycleEventsApiTests` completa una vez al final del bloque. Commit
   `test(quotations): expect unrecorded when the save fails after the message left`.

5. **Documentación.** Sin prueba: viñeta del enlace en `.claude/rules/quotations-pos-catalog.md` («el token viaja en el fragmento
   `#token=` del enlace del correo, nunca en la query: el fragmento no llega al servidor de la SPA»; nombra
   `TheLinkOfTheApprovalIsBuiltEscapedFromTheAppBaseUrl`) y `README.md` (~7068). Commit
   `docs: the project approval link carries its token in the fragment`.

Cierre del bloque: build de `src/Api` sin pipe; unitarias de Notifications, Tenancy, Quotations y Bootstrapper; las clases completas
`SendProjectQuotationApiTests`, `PublicProjectApprovalApiTests` y `QuotationLifecycleEventsApiTests`, una a la vez; revisión del
bloque. El gate (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra; como la prueba del paso 4 no está en el filtro del gate, esa
sesión la corre aparte, filtrada por nombre.

Al cerrar, la sesión comenta en https://trello.com/c/VCP01XEi el contrato nuevo del enlace (D-1: `#token=`, leer de `location.hash`,
quitarlo con `history.replaceState`, mandarlo en el cuerpo como hoy) y declara en el comentario de cierre: el cambio del enlace, el
resolver de Soporte incluido (D-3) y la encuesta de Soporte con `?token=` como deuda posible (D-1).

Cobertura: CA-1 → paso 1; CA-2 → paso 2; CA-3 → paso 3; CA-4 → paso 4.

## 7. Atajos prohibidos

- Mandar el token en el fragmento **y** en la query «por compatibilidad», o dejar un `?token=` de respaldo en el correo.
- Cambiar las rutas públicas o su cuerpo para «leer el fragmento» en el backend (el fragmento no llega al servidor; el contrato HTTP no
  cambia).
- Usar `PublicPagePaths` en `RequireCsrfHeaderMiddleware` (abriría CSRF a la cotización de proyecto).
- Un predicado único que junte tienda, comprador, Soporte y proyectos, o dejar uno de los tres puntos con su propio `||`.
- Dejar `IsBuyerPath` también en el middleware (dos copias de la regla del comprador).
- Dejar los literales `3`/`63` en `ValidateSlug`, en `TenantSlugs`, en `TenancyDbContext` o en cualquiera de los dos resolvers; generar
  una migración por el `HasMaxLength`.
- Volver el código a `quotation.send.failed`, o ajustar el esperado de la prueba al que salga sin el CA4 de 2026-12-11 como fuente.
- Pruebas que comparan una constante consigo misma (`Assert.Equal(TenantSlugs.MinLength, Tenant.SlugMinLength)` como única aserción):
  los esperados son literales.
- Editar `.cs` con `Set-Content`/`Out-File`; `dotnet build | tail` como build verde; dos corridas de integración a la vez.

## 8. Lo que queda al criterio del implementador

- El nombre de los métodos de `PublicPagePaths` (`IsTenantPublicPage`, `IsBuyer`) y si la lista de prefijos es un arreglo o dos `||`,
  siempre en ese único archivo.
- Si `PublicPagePathsTests` absorbe casos de `SupportPublicPathsTests`/`ProjectPublicPathsTests` (sin borrar las aserciones que atan cada
  prefijo a su grupo).
- Cómo lee la prueba del paso 4 la línea de tiempo (`ProjectPricingSupport.HistoryOfAsync` o el `GET` del historial).
- Si `ProjectQuotationEmailSenderTests` (Bootstrapper) cambia su URL de ejemplo a `#token=` por coherencia: no cambia su caso.
- La redacción de comentarios, de la viñeta de la regla y del README, tuteando.
