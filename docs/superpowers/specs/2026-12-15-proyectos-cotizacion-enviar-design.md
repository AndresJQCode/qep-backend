# Cotización de proyecto: envío por correo y aprobación del cliente (rebanada 6 de 6)

Tarjeta 497 «[backend] Cotización de proyecto: envío por correo y aprobación del cliente». Rama `feature/projects-quotation-send`, desde
`develop` `62add502a` (ya trae la rebanada 5, aprobar a mano). Spec base `2026-12-14-proyectos-cotizacion-design.md` (§7) y plan
`2026-12-14-proyectos-cotizacion.md` («Rebanada 6»), los dos sólo en la rama local `feature/proyectos-cotizacion`. Lo mergeado en
`develop` manda sobre el plan viejo; los nombres de este spec salen del código de `62add502a`.

## 1. Qué y por qué

Copia literal de la tarjeta:

> **Qué:** El cliente recibe la cotización por correo, la lee en una página sin iniciar sesión y la aprueba ahí, con o sin las fases
> opcionales. Necesidad: https://trello.com/c/UvP1xZpE. Rebanada 6 de 6. Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL,
> mesa «5 · Cotización: vista del cliente» (no lo abras).
>
> **Contrato (propuesto):**
> - POST /api/v1/tenants/{tenantId}/projects/quotations/{id}/send con If-Match, sin cuerpo: projects.manage. Envía al correo del
>   cliente; reenviar cambia el enlace.
> - POST /api/v1/public/projects/{tenantSlug}/quotation/lookup { token } → la vista del cliente y su estado.
> - POST /api/v1/public/projects/{tenantSlug}/quotation/approve { token, acceptedOptionalPhaseIds[] }.
> - Las dos públicas: sin sesión, con límite por IP y Cache-Control: no-store.
> - El correo lleva {App}/cotizacion/{tenantSlug}?token=…
> - Errores: quotation.project.customer_email_required (422), quotation.project.email_failed (502), quotation.approval.not_found (404),
>   quotation.approval.closed (409).
>
> **Términos:** Enlace de aprobación (ProjectApprovalLink): dirección secreta con que el cliente lee y aprueba la versión que se le
> envió — nuevo.
>
> **Criterios de aceptación:**
> - CA-1 El enlace abre la versión enviada. Editar, reenviar, anular o aprobar lo cierra, aunque el cliente tenga la página abierta.
> - CA-2 Un token mal formado, inexistente, de otra empresa, o de una empresa inactiva o sin el módulo recibe el mismo 404.
> - CA-3 Si el proveedor rechaza el correo, la cotización vuelve a su estado, el enlace se revoca y se puede reintentar.
> - CA-4 Aprobar dos veces devuelve la aprobada; una aprobación pública contra una manual deja una sola.
> - CA-5 La respuesta pública no trae tarifas, sugerido, comentarios ni lo que pidió el cliente.
> - CA-6 El token sólo está en el correo: ni en la base (guarda hash), el outbox, la auditoría, el historial o los logs.
> - CA-7 security-review antes de mergear.
>
> **Fuera:** enviar o aprobar por WhatsApp; aceptar una fase opcional después de aprobar; guardar IP o navegador.
> **Habilita:** https://trello.com/c/VCP01XEi. **Decisiones pendientes del owner:** ninguna.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL (mesa «5 · Cotización: vista del cliente»; no se abre en la ronda)

Necesidad: https://trello.com/c/UvP1xZpE

Evidencia: API

Los `.json` siguen el contrato `{ prueba, peticion, respuesta }` del plugin (`docs/evidencia.md`), en `TestResults/evidencia/`, escritos
por `tests/Shared/ApiEvidence.cs` (vía `QuotationsApiHarness.SendAsync(..., evidence: "<nombre>.json")` en la consola y
`ApiEvidence.WriteAsync` en las rutas públicas), con datos de seed del harness. El cuerpo público lleva la clave `token`, que el script de
subida redacta; **ninguna** evidencia guarda el correo enviado (lleva el token en la URL). La lista exacta está en §6.

Contrato final (lo que se implementa):

- `POST /api/v1/tenants/{tenantId}/projects/quotations/{quotationId}/send`, política `projects.manage`, `If-Match` obligatorio (428 sin
  él, 412 con versión vieja), sin cuerpo. 200 con el `ProjectQuotationDto` y su `ETag` (versión +1). `allowedActions` suma `Send` (al
  final) y, en `Sent`, `Update` y `Void` (el dominio ya los admite). `ProjectQuotationDto` suma `SentAt` (`DateTimeOffset?`, al final,
  default `null`). Errores: los 403 de siempre; 404 `quotation.quotation.not_found`; 422 `quotation.project.stage_invalid`,
  `quotation.quotation.not_editable`, `quotation.project.pricing_incomplete` (con `missing`), `quotation.project.customer_email_required`;
  409 `quotation.send.in_progress` (ya existe: otro envío en curso); 502 `quotation.project.email_failed`; 422 `quotation.send.unrecorded`
  (ya existe: el correo salió y no se pudo guardar el evento).
- `POST /api/v1/public/projects/{tenantSlug}/quotation/lookup`, cuerpo `{ "token": "…" }` → 200 `PublicProjectQuotationDto`:
  `{ tenantName, logoUrl, state: "Open" | "Approved", quotation: ProjectClientViewDto, approval: { approvedOn, acceptedOptionalPhaseIds } | null }`.
- `POST /api/v1/public/projects/{tenantSlug}/quotation/approve`, cuerpo `{ "token": "…", "acceptedOptionalPhaseIds": [] }` → 200 el mismo
  `PublicProjectQuotationDto` con `state: "Approved"`. Errores: 404 `quotation.approval.not_found`, 409 `quotation.approval.closed`, 422
  `validation.failed` con `errors.acceptedOptionalPhaseIds`, 429.
- Las dos públicas: anónimas, sin `If-Match`, con `X-Qep-Client: web` como el resto de la API (ver D-6), `Cache-Control: no-store` en
  toda respuesta (también 404, 409 y 429) y limitador por IP: 30/min la consulta, 10/min aprobar.
- Correo: `{Notifications:AppBaseUrl}/cotizacion/{tenantSlug}?token={token}`.

## 2. Diseño

### Piezas, capa y patrón

| Pieza (código) | Capa / módulo | Patrón |
| --- | --- | --- |
| **Enlace de aprobación** `ProjectApprovalLink` (entidad: `Id`, `TenantId`, `QuotationId`, `TokenHash` `byte[]`, `QuotationVersion`, `CreatedAt`, `RevokedAt?`, `ApprovedAt?`; `Issue`, `Revoke`, `MarkApproved`, `IsOpenFor(Quotation)`, `Approved(Quotation)`) | `Modules.Quotations.Domain`, archivo nuevo | Entidad propia con su repositorio, como `ProjectQuotationComment` |
| `ProjectSendUndo(QuotationStatus Status, DateTimeOffset? SentAt)`, `Quotation.EnsureProjectSendable()`, `Quotation.SendProject(...)`, `Quotation.RevertProjectSend(...)` | `Quotation.cs` | Transición del agregado, como `MarkProjectReady` / `ApproveProject` |
| `ProjectApprovalTokens` (`NewToken`, `HashOf`, `IsWellFormed`, `TokenLength = 43`) | `Modules.Quotations.Application` | Calco de `SupportSurveyTokens` |
| `IProjectApprovalLinkRepository` → `ProjectApprovalLinkRepository` | Application / Infrastructure | Repositorio con `tenantId` en todo método, como `IProjectQuotationCommentRepository` |
| `SendProjectQuotationCommand` / `Handler` | Application, archivo nuevo `SendProjectQuotation.cs` | Caso de uso con lease, como `SendQuotationHandler` (WhatsApp) |
| `IProjectQuotationEmail` (`ProjectQuotationEmail`, `ProjectQuotationEmailResult { Sent, Failed }`) → `ProjectQuotationEmailSender` | Application / Bootstrapper | Puerto con adaptador sobre `IEmailChannel`, calco de `IPurchaseOrderEmail` → `PurchaseOrderEmailSender` |
| `ProjectQuotationEmailTemplate` + `ProjectQuotationEmailInput` | `Modules.Notifications.Application` | Calco de `SupportSurveyEmailTemplate` |
| `IProjectApprovalUrls.Compose(slug, token)` → `ProjectApprovalUrls`; `AccountLinks.ProjectQuotationApproval(appBaseUrl, slug, token)` | Application / Bootstrapper / Notifications | Calco de `IWholesaleInvitationLinks` → `WholesaleInvitationLinks` |
| `IProjectQuotationBranding.LogoUrlAsync(tenantId)` → `ProjectQuotationBranding` | Application / Bootstrapper | Comparte con `SupportTenantBranding` un helper extraído (ver «Logo») |
| `ProjectPublicResolver` | Application | Calco de `SupportPublicResolver.ServedTenantAsync` |
| `PublicProjectApprovals` (busca y compone), `LookupPublicProjectQuotationHandler`, `ApprovePublicProjectQuotationHandler`, `ApprovePublicProjectQuotationValidator` | Application, archivo nuevo `PublicProjectApproval.cs` | Calco de `SupportPublicSurveys` / `LookupPublicSurveyHandler` / `AnswerPublicSurveyHandler` |
| `PublicProjectQuotationEndpoints` (`GroupPattern = "/api/v1/public/projects/{tenantSlug}"`) | `Modules.Quotations.Api` | Calco de `PublicSupportEndpoints` |
| `ProjectPublicPaths` (`Prefix = "/api/v1/public/projects/"`) | Bootstrapper | Calco de `SupportPublicPaths` |
| `RateLimiterPolicies.ProjectPublicLookup` / `ProjectPublicApprove` | `src/Api` | Ventana fija por IP con `SharedRateLimitPartitions.FixedWindow`, como `SupportPublicLookup` |
| `IQuotationAuditPublisher.PublishBySystem(...)` | Application / Infrastructure | Como `PublishByIntegration`, con `actorType = "System"` |
| Tabla `quotations.project_approval_links` | `QuotationsDbContext` + migración `AddProjectApprovalLinks` | Aditiva: sólo crea |

Glosario: **Enlace de aprobación** (`ProjectApprovalLink`) es nuevo y entra a `docs/glosario.md`; se usan **Cotización de proyecto**,
**Fase opcional**, **Plan de pagos** e **Hito**, **Líder**, **Tarifa** y **Espacio de trabajo** (`Tenant`) tal como están.

### D-1. El token: 32 bytes, sólo su hash en la base

`ProjectApprovalTokens.NewToken()` = `Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32))` (43 caracteres); `HashOf(token)` =
`SHA256.HashData(Encoding.UTF8.GetBytes(token))`; `IsWellFormed` = 43 caracteres `[A-Za-z0-9_-]`. Es el formato de `SupportSurveyTokens`
(mismo motivo: 256 bits de azar no se adivinan, así que un hash rápido basta; PBKDF2 es para el PIN de 6 dígitos). La base guarda
`token_hash bytea` con índice único; el token viaja una vez en el correo y vuelve en el **cuerpo** de las rutas públicas, nunca en una
ruta HTTP de la API (la página lo lee de su query y lo manda en el cuerpo). La búsqueda es por hash en la base: el token nunca se compara
en memoria; si alguna vez hace falta comparar, es `CryptographicOperations.FixedTimeEquals` sobre los hashes (como `ApiKeyMaterial.Matches`).

### D-2. Cuándo está abierto un enlace: por versión, no revocando en cada handler

`ProjectApprovalLink.IsOpenFor(quotation)` = `RevokedAt is null && ApprovedAt is null && quotation.Status == Sent && quotation.Version ==
QuotationVersion` (y el mismo tenant y cotización). `QuotationVersion` es la versión **después** de `SendProject` (que la sube). Así:

- **Editar** (`PUT /projects/quotations/{id}` sobre una `Sent`), **anular** (`Voided`), **vencer** (`Expired` por el barrido), **aprobar a
  mano** (`Approved`) o cualquier otro cambio que suba la versión (también `ReassignEstimator`, ver avisos) cierran el enlace sin tocar
  su fila, aunque el cliente tenga la página abierta: la siguiente consulta o aprobación lo lee cerrado (CA-1).
- **Reenviar** revoca explícitamente los enlaces sin revocar de esa cotización (`RevokedAt = now`) en el mismo guardado que emite el
  nuevo: queda uno solo abierto por cotización.
- **El correo rechazado** revoca el enlace recién emitido (D-4).
- **Aprobar por el enlace** pone `ApprovedAt`: ese enlace sigue abriendo la cotización, en solo lectura y con `state: "Approved"`
  (`Approved(quotation)` = `ApprovedAt is not null && quotation.Status == Approved`). Cualquier otro enlace de una aprobada está cerrado.

Alternativa descartada: revocar el enlace desde cada handler que edita, anula o aprueba (lo que decía el plan viejo). Hay que acordarse en
cada camino presente y futuro (el barrido de vencimiento, `ReassignEstimator`, el consumidor de Soporte…); uno olvidado deja aprobar una
versión que el cliente no recibió. La versión ya la sube todo cambio y es el token de concurrencia del agregado.

### D-3. El 404 uniforme y el tenant del slug

`ProjectPublicResolver.ResolveAsync(slug)`: slug recortado y en minúsculas, largo 3..63 (los límites de `Tenant.ValidateSlug`, como
`SupportPublicResolver`), `ITenantSlugDirectory.FindIdBySlugAsync`, `ITenantDirectory.GetStatusAsync == TenantStatus.Active` y
`ITenantModules.FindAsync` no nulo con `TenantModuleKeys.Projects` prendido. **Falla cerrado**: sin fila de módulos no se sirve (no usar
`ProjectModuleGuard.IsEnabledAsync`, que da `true` con fila nula por el stub). `PublicProjectApprovals.FindAsync(slug, token)` = resolver →
`ProjectApprovalTokens.IsWellFormed(token)` → `links.FindByTokenHashAsync(tenantId, HashOf(token))` (filtra por el tenant del slug: un token
de otra empresa no aparece) → `ProjectQuotationLoader` de esa cotización (sin plan o inexistente también es el 404). **Toda** causa lanza
la misma `ResourceNotFoundException(ProjectErrors.ApprovalNotFound, "The approval link was not found.")` desde un solo método
(`ProjectApprovalNotFound()`), así el cuerpo es idéntico salvo el `traceId` (CA-2). Ningún handler del grupo lee `IExecutionContext` ni la
cookie: el tenant sale del slug.

### D-4. Enviar, y deshacer si el proveedor rechaza

`SendProjectQuotationHandler`, en este orden (lo que va antes del lease es «un envío que nunca empezó»: no deja falla en la línea de
tiempo, como `SendQuotationHandler`):

1. `ProjectQuotationAccess.EnsureManagerAsync` (doble capa: tenant de la ruta + `projects.manage` → 403, módulo `projects` → 403
   `tenancy.module_not_enabled`). El permiso y la política ya existen (`QuotationsPermissions.ProjectManage`): no hay permiso nuevo.
2. `ProjectQuotationLoader.LoadAsync` (404). `Version != ExpectedVersion` → `RequestConcurrencyException("concurrency.conflict", …)` → 412.
3. `quotation.EnsureProjectSendable()`: sin plan `plan_required`; `Status` fuera de `Draft`/`Sent` → `not_editable` (reusa
   `EnsureEditable`); etapa distinta de `Ready` → `stage_invalid`; huecos de precio → `ProjectPricingIncompleteException` (el mismo
   `missing[]` que «lista»). Vigencia y empresa ya son huecos (`ValidUntilMissing`, `BillingAccountMissing`).
4. `customerLookup.FindAsync(tenant, quotation.ClientId)`: sin ficha o con `Email` vacío → `QuotationsDomainException(
   ProjectErrors.CustomerEmailRequired, "El cliente no tiene correo: agrégalo en su ficha para enviarle la cotización.")` → 422.
5. Slug (`ITenantDirectory.GetSlugAsync`), nombre y ajuste regional (`GetRegionalSettingsAsync`) del tenant.
6. `sendLeases.TryAcquireAsync(tenant, SendLeaseDocument.Quotation, id, SendQuotationHandler.SendLeaseDuration, CancellationToken.None)`
   → si no, 409 `quotation.send.in_progress` (fuera del `try`).
7. `try` — **Guardado A** (token del request): `sentBy` (`QuotationAdvisorResolver`), `token = NewToken()`, `isResend = Status == Sent`,
   `undo = quotation.SendProject(sentBy, now)` (Status `Sent`, `SentAt = now`, `Touch`: versión +1); revocar los enlaces sin revocar
   (`links.ListUnrevokedAsync` → `Revoke(now)`); `links.Add(ProjectApprovalLink.Issue(tenant, quotation.Id, HashOf(token),
   quotation.Version, now))`; historial `Sent`/`Resent` con `QuotationChangeSummary.ProjectSent()` / `ProjectResent()` («Enviada al
   correo del cliente con su enlace de aprobación.» / «Reenviada…», sin la dirección); auditoría `quotation.project.sent` /
   `quotation.project.resent`; `SaveChangesAsync`. Un 412 aquí (otro cambió en medio) no mandó nada.
8. **Correo** con `CancellationToken.None` (el estado ya está guardado; cortar el request no puede dejar «enviada sin saber»): 
   `email.SendAsync(new ProjectQuotationEmail(customer.Email, tenantName, quotation.QuotationNumber, plan.Name, validUntilText,
   urls.Compose(slug, token), language))`, con `validUntilText` = `ValidUntil` en `RegionalDateFormat.Pattern(regional.DateFormat)` e
   idioma `SupportedLanguages.OrDefault(regional.Language)`. El adaptador nunca lanza: `Sent` o `Failed`.
9. `Sent` → **Guardado B** (`CancellationToken.None`): `lifecycleEvents.PublishSent(quotation, now)` (`quotations.quotation.sent.v1`, el de
   siempre: Pipeline lo lee igual, y en reenvío también, H5) y `SaveChangesAsync`. Si falla, `QuotationsDomainException(
   "quotation.send.unrecorded", …, inner)` → 422: es la regla de `quotations-pos-catalog` para lo que sigue a que el proveedor aceptó.
   El evento va **sólo con el envío aceptado** (spec base §7.6): si saliera en A, un envío rechazado dejaría un negocio en el embudo.
10. `Failed` → **Guardado C** (`CancellationToken.None`): `quotation.RevertProjectSend(undo, now)` (Status y `SentAt` de antes, versión +1
    sin tocar `UpdatedBy`, como `Expire`), `link.Revoke(now)`, historial `SendFailed` con `QuotationChangeSummary.SendFailed(
    QuotationSendStage.Email)` (valor nuevo al final; el enum no se guarda en ninguna tabla) y `SaveChangesAsync`. Si C cae con
    `RequestConcurrencyException` (alguien cambió la cotización entre A y C: su cambio gana), se revoca el enlace en su propia sentencia
    (`links.RevokeAsync(tenant, linkId, now, None)`, `ExecuteUpdate`), se anota la falla con `IQuotationSendFailureLog` y se sigue. En los
    dos casos: `UpstreamServiceException(ProjectErrors.EmailFailed, "The email provider rejected the quotation email.")` → 502. Se puede
    reintentar (CA-3): el lease se soltó y la cotización quedó como estaba.
11. `finally`: `sendLeases.ReleaseAsync(..., CancellationToken.None)` dentro de `try/catch` que loguea (calco de `SendQuotationHandler`).
12. `composer.ComposeAsync`; el endpoint pone el `ETag`.

Si el proceso muere entre A y el correo, la cotización queda `Sent` con un enlace que abre y quizá sin correo: se reenvía (spec base §7.5:
nunca queda un correo con un enlace que no abre). El lease vence solo a los cinco minutos.

### D-5. Aprobar por el enlace

`ApprovePublicProjectQuotationHandler`: `PublicProjectApprovals.FindAsync` (404) → si `link.Approved(quotation)`: devuelve la aprobada sin
cambiar nada, aunque el cuerpo traiga otras fases (CA-4) → si `!link.IsOpenFor(quotation)`: `ResourceConflictException(
ProjectErrors.ApprovalClosed, "This approval link is no longer open.")` → 409 → validador (`AcceptedOptionalPhaseIds` obligatoria, sin
`Guid.Empty`, sin repetidos, a lo sumo `ProjectPlanLimits.Phases`: la regla se **extrae** de `ApproveProjectQuotationValidator` a una
extensión compartida, no se copia) → cada id es fase opcional de esta cotización (la misma comprobación del manual, extraída a un helper
compartido con `ApproveProjectQuotationHandler`) → `today = tenantClock.GetAsync(tenant).Today` → `quotation.ApproveProject(today,
ProjectApprovalChannel.Link, accepted, recordedBy: null, now)` (el método ya existe y ya admite `null`) → `link.MarkApproved(now)` →
historial `Approved` con `QuotationChangeSummary.ProjectApproved(Link)` («Aprobada por el cliente (enlace).», ya existe) →
`lifecycleEvents.PublishProjectApproved` → `auditPublisher.PublishBySystem(tenant, "quotation.project.approved", id, "success", now)` (sin
persona: actor `System`) → `SaveChangesAsync`.

**Carreras.** Si el guardado cae con `RequestConcurrencyException` (412 de `QuotationsUnitOfWork`), el handler relee sin rastreo la
cotización y el enlace: si `link.Approved(quotation)` (ganó otra aprobación por este mismo enlace) devuelve la aprobada (200); si no (ganó
la aprobación manual, una edición o una anulación), 409 `quotation.approval.closed`. En la consola el perdedor ve el 412 de siempre. Así
una pública contra una manual deja una sola (CA-4) y el historial, la auditoría y el evento del perdedor se van con su transacción.

`LookupPublicProjectQuotationHandler`: `FindAsync` → `Approved` → 200 `state: "Approved"`; abierto → 200 `state: "Open"`; si no, 409.

### D-6. Superficie pública: CSRF, CORS, `no-store`, límite por IP y log de fallas

- **Grupo** `PublicProjectQuotationEndpoints.MapPublicProjectQuotationEndpoints(lookupPolicy, approvePolicy)`: `MapGroup(GroupPattern)`,
  `.AllowAnonymous()`, `RequestSizeLimitAttribute(16_384)`; `POST /quotation/lookup` con `lookupPolicy` y `POST /quotation/approve` con
  `approvePolicy`. Se mapea en `src/Api/Program.cs` junto a `MapPublicSupportEndpoints`.
- **CSRF: sin excepción.** La página vive en la SPA (`{App}/cotizacion/…`, origen de `Cors:AllowedOrigins`) y la SPA manda `X-Qep-Client:
  web` siempre (`RequireCsrfHeaderMiddleware`). Soporte necesitó la excepción porque su página es **otro sitio**; aquí no hace falta, y
  dejar la defensa puesta es lo más seguro. Tampoco hay política CORS propia: la de la SPA ya cubre el origen.
- **`no-store`** en toda respuesta, también 404/409/429 y lo que sale por excepción: `BuyerNoStoreMiddleware` suma
  `ProjectPublicPaths.IsProjectPublic(path)` (va antes del limitador, por eso cubre el 429).
- **Límite por IP**: `RateLimiterPolicies.ProjectPublicLookup` (30/min) y `ProjectPublicApprove` (10/min), particionados por
  `Connection.RemoteIpAddress` (que `UseForwardedHeaders` ya corrigió), con `Shared(httpContext).FixedWindow` en `Program.cs`. El 429 lleva
  `Retry-After` (`ExternalRateLimitRejection` suma el prefijo) y no deja fila en `RequestFailureCapture` (ruido anónimo, como Soporte).
- `ProjectPublicPathsTests` ata `ProjectPublicPaths.Prefix` a `PublicProjectQuotationEndpoints.GroupPattern` (Bootstrapper no ve los `.Api`).

### D-7. Qué devuelve la página (CA-5)

`PublicProjectQuotationDto(string TenantName, string? LogoUrl, string State, ProjectClientViewDto Quotation, PublicProjectApprovalDto?
Approval)` con `PublicProjectApprovalDto(DateOnly ApprovedOn, IReadOnlyList<Guid> AcceptedOptionalPhaseIds)`. La vista es la de
`ProjectClientViews.ComposeAsync` (la misma de la consola y del PDF; con aprobación ya lee los montos congelados), que por construcción no
tiene dónde poner tarifas, sugerido, roles, comentarios, lo que pidió el cliente, el estimador ni los tipos de servicio. La aprobación
pública no trae `channel` ni `recordedBy`. El logo es lo que D-11 de la rebanada 4 dejó para la página pública.

**Logo.** `IProjectQuotationBranding` → `ProjectQuotationBranding` (Bootstrapper). La lógica de `SupportTenantBranding.LogoUrlAsync`
(logo del tenant publicado y del mismo tenant → `ITenantLogoStorage.GetUrl`) se **extrae** a un helper interno de Bootstrapper que usan los
dos adaptadores; no se copia.

### D-8. El correo

`ProjectQuotationEmailTemplate.Render(ProjectQuotationEmailInput(ToAddress, TenantName, QuotationNumber, ProjectName, ValidUntil, Uri
ApprovalUrl, Language))`, `TemplateRef = "quotations.project-quotation.v1"`: asunto `«{TenantName} te envía la cotización
{QuotationNumber}»` (nunca el token), texto y HTML con el enlace como `Uri.AbsoluteUri`, escapado (`WebUtility.HtmlEncode`), y el nombre
del proyecto escapado (lo escribió el líder). Tutea. En `es-ES` dice «presupuesto» (plan viejo, 6.2). `ProjectQuotationEmailSender`
(calco de `PurchaseOrderEmailSender`): cualquier excepción del canal es `Failed` y el log lleva **sólo el tipo** de la excepción (el
mensaje del proveedor puede traer la dirección; el cuerpo trae el token). `AccountLinks.ProjectQuotationApproval` escapa el slug y el token
con `Uri.EscapeDataString`.

### D-9. Persistencia y migración

`quotations.project_approval_links`: `id uuid PK`, `tenant_id uuid NOT NULL`, `quotation_id uuid NOT NULL` FK a `quotations.quotations(id)`
`ON DELETE CASCADE`, `token_hash bytea NOT NULL`, `quotation_version bigint NOT NULL`, `created_at timestamptz NOT NULL`, `revoked_at
timestamptz NULL`, `approved_at timestamptz NULL`. Índices: `IX_project_approval_links_token_hash` (único) y
`IX_project_approval_links_tenant_quotation` (`tenant_id`, `quotation_id`). Un 23505 por hash es imposible en la práctica (256 bits): no se
traduce. Sin columna de IP ni de navegador (Fuera).

Migración `AddProjectApprovalLinks` (Quotations), con el factory de diseño (`build-y-despliegue`): **`Up` = `CreateTable` + índices, nada
más**; ninguna fila de otra tabla cambia. `Down` = `DropTable` (permitido en el `Down`). Antes del merge se revisa el `Up` y se le informa
al owner (regla dura). `QuotationsTenantDataPurger.Tables` declara `("quotations", "project_approval_links")`; el borrado de
`quotations.quotations` lo arrastra en cascada (sin `DELETE` propio, como `project_quotation_comments`).

### D-10. Evento, auditoría e historial sin token (CA-6)

`sent.v1` y `approved.v1` usan los payloads de siempre (`SentPayload`): no tienen campo para el token. La auditoría lleva acción e id de la
cotización. El historial lleva textos fijos. Ningún log nuevo lleva el token, la URL, el hash ni la dirección: sólo id de cotización y
tipo de excepción. El token sólo existe en memoria entre el guardado A y el correo. Lo amarra `TheTokenIsNowhereButInTheEmail` (§6).

### D-11. Validación y claves de `ValidationErrorKeys.snapshot.txt`

El envío no tiene cuerpo: sin validador. Aprobar por el enlace suma `ApprovePublicProjectQuotationValidator`, sobre el comando, con una
sola clave: `Modules.Quotations.Application.ApprovePublicProjectQuotationValidator | . | acceptedOptionalPhaseIds`. El token **no** se
valida con FluentValidation (un token mal formado es el 404 uniforme, no un 422 que diga «la forma está mal»).

### Riesgo de rollout

Aditivo: una tabla nueva que un pod de la rebanada 5 no lee; `Sent`, `Resent`, `SendFailed` y `Approved` ya existen en los enums
guardados como texto; `QuotationSendStage` no se guarda. Sin worker nuevo: `MultiReplicaInventory` no cambia. La rebanada 5 tiene que
estar en producción antes (aprobar por el enlace escribe `ProjectApprovalChannel.Link`, que la 5 ya lee).

### Alternativas descartadas

1. **Guardar el token en claro** o cifrado reversible: quien lea la base (o un respaldo) aprueba por el cliente. Hash, como la encuesta.
2. **Mandar primero el correo y guardar después** (el orden del WhatsApp): si el guardado falla, el cliente recibe un enlace que no abre.
   Se guarda primero y se deshace si el proveedor rechaza (spec base §7).
3. **El correo por el outbox** (worker de Notifications): el token viajaría en el payload del outbox (CA-6).
4. **Revocar en cada handler que cambia la cotización**: ver D-2.
5. **Excepción de CSRF por prefijo** (como Soporte, lo que pedía el plan viejo): innecesaria porque la página es de la SPA; abrirla sería
   ensanchar la superficie sin motivo.
6. **409 distinto por causa** (revocado, vencido, anulado, editado) o 404 distinto por causa: el primero le cuenta al cliente lo que no le
   toca; el segundo deja sondear slugs y tokens (CA-2).
7. **Camino corto: reutilizar `Quotation.Send`.** No sirve: `EnsureSendable` → `EnsureProjectComplete` rechaza toda cotización con plan
   (`Kind = Project` y `ProjectScope = null`) con `quotation.project.incomplete`, y exige partes de facturación que el plan no usa.
8. **Exponer el enlace en la respuesta de `send`** (para «copiar»): rompe CA-6. Fuera de esta tarjeta.

### Desviaciones y avisos para el owner (van también al comentario de cierre, para «Code Review»)

- **Contrato nuevo para el frontend:** `Send` en `allowedActions`, `Update` y `Void` también en `Sent`, `SentAt` en el detalle, la forma
  de `PublicProjectQuotationDto`, `state` (`Open`/`Approved`) y que la página manda `X-Qep-Client: web` y el token en el cuerpo. La página
  debe sacar el token de la URL sin dejarlo en `Referer` (política `no-referrer`) ni en analítica: va en la tarjeta `[frontend]`
  (https://trello.com/c/VCP01XEi).
- **Reusa códigos que ya existen** además de los cuatro de la tarjeta: `quotation.send.in_progress` (409) y `quotation.send.unrecorded`
  (422), con el mismo significado que en el envío por WhatsApp.
- **Cualquier subida de versión cierra el enlace**, también `ReassignEstimator` (Soporte reasigna la tarea de estimación de una enviada):
  el líder reenvía. Es el precio de no depender de que cada camino se acuerde de revocar (D-2).
- **Un reenvío rechazado** deja la cotización `Sent` como estaba, pero el enlace anterior ya quedó cerrado (lo revocó el guardado A y la
  versión subió dos veces): el cliente necesita el siguiente reenvío.
- **Una `Sent` con la vigencia vencida que el barrido aún no tomó** no se puede aprobar ni consultar por el enlace: es el mismo
  `409 quotation.approval.closed` (corregido por la revisión de seguridad; «hoy» es el de la zona de la empresa y el día en que vence
  todavía vale). La aprobación a mano no cambia (rebanada 5) y una ya aprobada se sigue mostrando.
- **Desviación del plan viejo:** sin excepción de CSRF (D-6); sin `ProjectSendUndo` como parámetro de un `RevertSend` general (es
  `RevertProjectSend`, propio del plan); el enlace guarda `approved_at` en vez de una columna de versión aprobada.

**Desviaciones de este spec al implementarlo:**

- **D-5, relectura antes de decir «cerrado»** (`PublicProjectApprovals.FindSettledAsync`). Motivo: el enlace y la cotización se leen en dos
  consultas, y dos aprobaciones a la vez daban un 409 falso a una de ellas.
- **D-3, el resolver expone `ServedTenantAsync`** y no `ResolveAsync`. Motivo: dice lo que garantiza (una empresa que se sirve), como el
  método de Soporte que imita.
- **D-4, auditoría `quotation.project.send_failed`** (`failure`) en el guardado C. Motivo: sin ella la auditoría queda diciendo sólo
  «enviada» de un envío que se deshizo.
- **D-4, el deshacer que cae se maneja con cualquier causa,** no sólo concurrencia, y su texto del historial es otro: «…no pudimos
  restaurarla. Revisa su estado antes de reintentar». Motivo: el enlace tiene que quedar cerrado siempre, y «quedó como estaba» sería falso.
- **D-4, el fallo del guardado B anota `SendFailed` (etapa `Persistence`)** por `IQuotationSendFailureLog`. Motivo: sin eso el historial dice
  «enviada» sin avisar que no se registró; es lo que hace el envío por WhatsApp.
- **D-4, un timeout del proveedor es rechazo, y una aprobación del cliente entre A y C se mantiene** aunque la revocación marque su enlace.
  Sin cambio de comportamiento: queda comentado en el código.
- **D-8, la concordancia del correo** sigue al género del documento («válida», «revísala» con «cotización»).
- **D-8, el adaptador de correo deja pasar la cancelación** (no es «nunca lanza»). Motivo: calco de `PurchaseOrderEmailSender`; el handler
  llama con `CancellationToken.None`, así que en el envío siempre responde `Sent` o `Failed`.
- **Registro del repositorio en `QuotationsInfrastructureExtensions`** y no en `QuotationsRegistration`. Motivo: es `internal` de
  Infrastructure.
- **Índice `IX_project_approval_links_quotation_id`,** además de los dos de D-9. Motivo: EF lo crea por la FK.
- **Cuerpos públicos enlazados con minimal API,** sin copiar `ReadBodyAsync` de Soporte. Motivo: no duplicar; el 400 y el 413 los da
  `ApiExceptionHandler`.
- **Pruebas:** `Bootstrapper.UnitTests` referencia `Quotations.Api` (fuera de «Archivos»; sin eso `ProjectPublicPathsTests` no compila);
  `ReadyAsync`, `EventsOfAsync` e `HistoryDetailsOfAsync` viven en `ProjectPricingSupport`; el harness confía en `10.50.0.0/24` para dar una
  IP por visitante; las de persistencia van en clase propia (§8); las consultas públicas de las pruebas de 2.2 se añadieron en el bloque 3,
  porque la ruta no existía; en `TwoSendsAtOnceSendOneEmail` el segundo envío usa la versión nueva para llegar al lease (con la vieja es 412
  antes, por el orden de D-4).
- **Edición:** varios `.cs` se editaron con scripts que conservan bytes y saltos de línea, no con la herramienta de edición.

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| `ProjectApprovalTokens` | `src/Modules/Support/Modules.Support.Application/Surveys/SupportSurveyTokens.cs` |
| `ProjectApprovalLink` + repositorio + mapeo | `src/Modules/Quotations/Modules.Quotations.Domain/ProjectQuotationComment.cs`, `…Infrastructure/Persistence/ProjectQuotationCommentRepository.cs`, `ConfigureProjectQuotationComment` en `QuotationsDbContext.cs` |
| `RevokeAsync` en su propia sentencia | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/DocumentSendLeases.cs` |
| `EnsureProjectSendable` / `SendProject` / `RevertProjectSend` | `Quotation.EnsureProjectApprovable`, `ApproveProject`, `Send`, `Expire` en `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs` |
| `SendProjectQuotationHandler` (lease, `finally`, `unrecorded`, falla anotada) | `src/Modules/Quotations/Modules.Quotations.Application/SendQuotation.cs`; acceso y versión de `ApproveProjectQuotation.cs` |
| `IProjectQuotationEmail` / `ProjectQuotationEmailSender` | `IPurchaseOrderEmail` y `src/Bootstrapper/PurchaseOrderEmailSender.cs` |
| `ProjectQuotationEmailTemplate` | `src/Modules/Notifications/Modules.Notifications.Application/SupportSurveyEmailTemplate.cs` (enlace) y `PurchaseOrderEmailTemplate.cs` (fecha ya formateada) |
| `IProjectApprovalUrls` / `AccountLinks.ProjectQuotationApproval` | `src/Bootstrapper/WholesaleInvitationLinks.cs`, `src/Modules/Notifications/Modules.Notifications.Application/AccountLinks.cs` |
| `ProjectQuotationBranding` + helper extraído | `src/Bootstrapper/SupportTenantBranding.cs` |
| `ProjectPublicResolver` | `src/Modules/Support/Modules.Support.Application/Public/SupportPublicResolver.cs` |
| `PublicProjectApprovals` y sus handlers | `src/Modules/Support/Modules.Support.Application/Public/PublicSurveys.cs` |
| `PublicProjectQuotationEndpoints` | `src/Modules/Support/Modules.Support.Api/PublicSupportEndpoints.cs` (`/surveys/lookup`, `/surveys/answer`) |
| `ProjectPublicPaths` y sus usos | `src/Bootstrapper/SupportPublicPaths.cs`; `BuyerNoStoreMiddleware.cs`; `src/Api/ExternalRateLimitRejection.cs`; `src/Api/RequestFailureCapture.cs` |
| Políticas del limitador | `SupportPublicLookup` en `src/Api/Program.cs` y `src/Api/RateLimiterPolicies.cs` |
| `PublishBySystem` | `PublishByIntegration` en `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationAuditPublisher.cs` |
| Migración `AddProjectApprovalLinks` | `20261215100217_AddProjectQuotationPlan.cs` (tabla de comentarios con FK en cascada) |
| Registro | `src/Bootstrapper/Registration/QuotationsRegistration.cs` (handlers, validador, repositorio, adaptadores) |
| Pruebas del envío (lease, retención, falla de guardado) | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationSendVoidApiTests.cs` (`TwoSendsAtOnceDeliverOneMessageAndTheSecondIs409`), `QuotationLifecycleEventsApiTests.cs` (`SaveFailure.FailWhenSaving`), `WhatsAppTestDoubles.cs` (`HoldSends`/`ReleaseSends`) |
| Doble del canal de correo | `RecordingEmailChannel` de `tests/Modules/Notifications/Modules.Notifications.IntegrationTests/NotificationsDeliveryHarness.cs` |
| Pruebas públicas (404 uniforme, cookie, logs en Trace, IP propia) | `tests/Modules/Support/Modules.Support.IntegrationTests/SupportPublicSurveyApiTests.cs` (`AnUnknownOrMalformedTokenIs404WithTheSameBody`), `SupportPublicSurfaceApiTests.cs` (`ThePublicSurveyRoutesIgnoreTheSessionCookieWithRealAuth`), `SupportPublicFilingApiTests.cs` (`ThePinNeverReachesLogsAuditOrEvents`, `RigAsync(visitorIp)`), `SupportPublicHarness.cs` (`Logs`, `SupportPublicRealAuthHost`) |
| Prueba del prefijo | `tests/Bootstrapper/Bootstrapper.UnitTests/SupportPublicPathsTests.cs` |
| Aprobación y literales 40/30/30 | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectApprovalApiTests.cs`, `ProjectPricingSupport.cs` |
| Migración aditiva | `ProjectQuotationsMigrationTests.TheApprovalMigrationOnlyAddsANullableColumn` |
| Adaptador de correo | `tests/Bootstrapper/Bootstrapper.UnitTests/PurchaseOrderEmailSenderTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` (raíz): TDD con RED y GREEN literales; no inventar; **el `Up` nunca borra datos** y se revisa antes del merge; doble capa
  tenant + permiso con 403; status HTTP sólo en `src/Api/ApiExceptionHandler.cs`; auditoría y outbox en la misma transacción; BFF (motivo
  en el DTO); nunca imprimir secretos (el token es uno); commits con `Session:` y `Co-Authored-By:`; `.cs` sólo con la herramienta de
  edición; `dotnet build` sin pipe; ejecución por bloques.
- `.claude/rules/quotations-pos-catalog.md`: el lease de envío (`IDocumentSendLeases`, 409 fuera del `try`, `finally` con
  `CancellationToken.None`, lo que sigue a que el proveedor aceptó guarda con `None` y si falla es `unrecorded`); el payload de los eventos
  es contrato con Pipeline; un handler nuevo de `/projects/quotations` usa `ProjectQuotationLoader`; la vista del cliente nunca trae
  tarifas, sugerido, comentarios ni lo que pidió el cliente; la aprobación se congela en `project_approval` y no se recalcula; `Link` ya se
  lee.
- `.claude/rules/soporte-formulario-publico.md` (precedente del grupo público): el tenant sale del slug y nunca de la sesión; lo que toca
  CSRF/cookie va en un host con autenticación real; nada secreto a logs, auditoría ni eventos, con prueba en `Trace`.
- `.claude/rules/infra-valkey-sesiones.md`: los limitadores salen de `SharedRateLimitPartitions` (en memoria o Valkey); la partición es la
  IP ya corregida por `UseForwardedHeaders`.
- `.claude/rules/tenancy-y-servicios.md`: slug, estado y módulos del tenant se leen por los puertos de Tenancy; fallar cerrado.
- `.claude/rules/build-y-despliegue.md`: migración con el factory de diseño
  (`dotnet ef migrations add AddProjectApprovalLinks --project src/Modules/Quotations/Modules.Quotations.Infrastructure --context QuotationsDbContext -o Persistence/Migrations`);
  expand/contract con pods viejos; `MultiReplicaInventory` no cambia.
- `.claude/rules/pruebas-y-entorno-local.md`: harness compartido, una corrida de integración a la vez, filtrada por nombre mientras se
  itera.
- `.claude/rules/sql-entre-modulos.md`: no aplica (ningún adaptador lee tablas de otro módulo por SQL).
- `.claude/rules/messaging.md`: no aplica (no hay WhatsApp en esta tarjeta).
- `docs/glosario.md`: entra **Enlace de aprobación**.

## 5. Archivos

Crear:

- `src/Modules/Quotations/Modules.Quotations.Domain/ProjectApprovalLink.cs`: el enlace, cuándo abre y cuándo mostró una aprobada.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectApprovalTokens.cs`: generar, hashear y reconocer el token.
- `src/Modules/Quotations/Modules.Quotations.Application/IProjectApprovalLinkRepository.cs`: buscar por hash y tenant, listar sin revocar, agregar, revocar aparte.
- `src/Modules/Quotations/Modules.Quotations.Application/IProjectQuotationEmail.cs`: puerto del correo (`ProjectQuotationEmail`, `ProjectQuotationEmailResult`).
- `src/Modules/Quotations/Modules.Quotations.Application/IProjectApprovalUrls.cs`: puerto de la URL del correo.
- `src/Modules/Quotations/Modules.Quotations.Application/IProjectQuotationBranding.cs`: puerto del logo público.
- `src/Modules/Quotations/Modules.Quotations.Application/SendProjectQuotation.cs`: comando y handler del envío (D-4).
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectPublicResolver.cs`: del slug al tenant servido, o el 404.
- `src/Modules/Quotations/Modules.Quotations.Application/PublicProjectApproval.cs`: `PublicProjectApprovals`, consulta, aprobación, validador.
- `src/Modules/Quotations/Modules.Quotations.Application/PublicProjectQuotationDtos.cs`: `PublicProjectQuotationDto`, `PublicProjectApprovalDto`, los cuerpos.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/ProjectApprovalLinkRepository.cs`: el repositorio.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/Migrations/<timestamp>_AddProjectApprovalLinks.cs` (+ `.Designer.cs`): la tabla.
- `src/Modules/Quotations/Modules.Quotations.Api/PublicProjectQuotationEndpoints.cs`: el grupo público.
- `src/Modules/Notifications/Modules.Notifications.Application/ProjectQuotationEmailTemplate.cs`: el correo.
- `src/Bootstrapper/ProjectQuotationEmailSender.cs`: adaptador del correo.
- `src/Bootstrapper/ProjectApprovalUrls.cs`: adaptador de la URL.
- `src/Bootstrapper/ProjectQuotationBranding.cs`: adaptador del logo.
- `src/Bootstrapper/TenantPublicLogo.cs` (o el nombre que elija el implementador): helper extraído de `SupportTenantBranding`.
- `src/Bootstrapper/ProjectPublicPaths.cs`: el prefijo público.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectApprovalLinkTests.cs`: cuándo abre un enlace.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectApprovalTokensTests.cs`: forma y hash del token.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/SendProjectQuotationApiTests.cs`: envío, reenvío, rechazo, carrera, CA-6.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/PublicProjectApprovalApiTests.cs`: consulta y aprobación públicas.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/EmailTestDoubles.cs`: `RecordingEmailChannel` con falla y retención.
- `tests/Modules/Notifications/Modules.Notifications.UnitTests/ProjectQuotationEmailTemplateTests.cs`: el correo.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectQuotationEmailSenderTests.cs`: falla del canal y log.
- `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectPublicPathsTests.cs`: prefijo atado al grupo.

Modificar:

- `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs`: `EnsureProjectSendable`, `SendProject`, `RevertProjectSend`, `ProjectSendUndo`.
- `src/Modules/Quotations/Modules.Quotations.Domain/ProjectErrors.cs`: `CustomerEmailRequired`, `EmailFailed`, `ApprovalNotFound`, `ApprovalClosed` (y su resumen: ya no todos son 422).
- `src/Modules/Quotations/Modules.Quotations.Domain/QuotationSendStage.cs`: `Email` al final.
- `src/Modules/Quotations/Modules.Quotations.Application/QuotationChangeSummary.cs`: `ProjectSent`, `ProjectResent`, motivo de `Email`.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationActions.cs`: `Send` al final; `Update` y `Void` también en `Sent`.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationDtos.cs`: `ProjectQuotationDto.SentAt` (al final, default `null`).
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationComposer.cs`: llena `SentAt`.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationValidators.cs`: regla de fases aceptadas extraída y compartida.
- `src/Modules/Quotations/Modules.Quotations.Application/ApproveProjectQuotation.cs`: usa el helper compartido de «fases opcionales de esta cotización».
- `src/Modules/Quotations/Modules.Quotations.Application/IQuotationAuditPublisher.cs` y `…Infrastructure/Persistence/QuotationAuditPublisher.cs`: `PublishBySystem`.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs`: `ProjectApprovalLinks` y su mapeo.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/Migrations/QuotationsDbContextModelSnapshot.cs`: lo regenera EF.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsTenantDataPurger.cs`: declara la tabla.
- `src/Modules/Quotations/Modules.Quotations.Api/ProjectQuotationEndpoints.cs`: `POST /{quotationId:guid}/send`.
- `src/Modules/Notifications/Modules.Notifications.Application/AccountLinks.cs`: `ProjectQuotationApproval`.
- `src/Bootstrapper/SupportTenantBranding.cs`: delega en el helper extraído.
- `src/Bootstrapper/BuyerNoStoreMiddleware.cs`: `no-store` del prefijo nuevo.
- `src/Bootstrapper/Registration/QuotationsRegistration.cs`: handlers, validador, repositorio, resolver y adaptadores.
- `src/Api/RateLimiterPolicies.cs` y `src/Api/Program.cs`: las dos políticas y el `Map` del grupo.
- `src/Api/ExternalRateLimitRejection.cs`: `Retry-After` del prefijo nuevo.
- `src/Api/RequestFailureCapture.cs`: sin fila por el 429 del prefijo nuevo.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: la clave nueva (D-11).
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationsApiHarness.cs`: el canal de correo doble (`Email`, con `Reset` en `ResetTestDoubles`) y la captura de logs en `Trace`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPlanQuotationTests.cs`: enviar, reenviar, deshacer.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectQuotationActionsTests.cs`: `Send`, `Update` y `Void` en `Sent`.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationsMigrationTests.cs`: la migración sólo crea.
- `.claude/rules/quotations-pos-catalog.md`: regla nueva del enlace (hash, cierre por versión, orden del envío, 404 uniforme, sin token en logs).
- `docs/glosario.md`: **Enlace de aprobación** (`ProjectApprovalLink`).
- `README.md` (rutas de `/projects/quotations`, ~línea 6830, y una sección de las rutas públicas de proyectos): `send`, `lookup`, `approve`, límites y errores.

`docs/estado.md` y su registro **no** se tocan en la rama (se actualizan en `develop` al mergear).

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por tarea. RED de compilación con la salida del build; la integración filtrada por
nombre mientras se itera y la clase completa una vez al final del bloque. El gate (`.\scripts\test-feature.ps1`) y el `security-review`
(CA-7) los corre la sesión que cierra la rama.

### Bloque 1 — Dominio, token y tabla (CA-1, CA-6)

**Tarea 1.1: enviar, deshacer y el enlace (unitarias).** Primero:

- `ProjectPlanQuotationTests.SendingAReadyDraftMarksItSentAndBumpsTheVersionOnce`: con `ProjectPricingFixtures.PricedQuotation()` llevada a
  `Ready` → `SendProject` deja `Sent`, `SentAt = now`, versión +1 y devuelve `ProjectSendUndo(Draft, null)`.
- `ResendingKeepsItSentAndReturnsThePreviousSentAt`: sobre una `Sent` → sigue `Sent`, versión +1, `undo = (Sent, SentAt anterior)`.
- `OnlyAReadyDraftOrASentOneCanBeSent` (`[Theory]`): `Estimating`/`Pricing` → `quotation.project.stage_invalid`; `Approved`/`Voided`/
  `Expired` → `quotation.quotation.not_editable`; con huecos → `ProjectPricingIncompleteException`; sin plan → `plan_required`; la versión no
  se mueve.
- `RevertingASendRestoresStatusAndSentAt`: `Draft→Sent→Revert` deja `Draft`, `SentAt` nulo, versión +2 en total y `UpdatedBy` del envío
  intacto; desde un reenvío vuelve a `Sent` con el `SentAt` anterior.
- `ProjectApprovalLinkTests.ALinkOpensOnlyTheSentVersionItWasIssuedFor`: abierto con `Sent` y la misma versión; cerrado con versión +1,
  `Draft`, `Voided`, `Expired`, `Approved`, revocado, o de otra cotización/tenant.
- `ProjectApprovalLinkTests.TheLinkThatApprovedKeepsShowingTheApproval`: `MarkApproved` + cotización `Approved` → `Approved(q)` true y
  `IsOpenFor(q)` false; otro enlace de la misma aprobada → los dos false.
- `ProjectApprovalLinkTests.RevokingIsIdempotentAndNeverReopens`.
- `ProjectApprovalTokensTests.ATokenIs43Base64UrlCharactersAndItsHashIsSha256`: `NewToken()` cumple `IsWellFormed` y dos seguidos
  difieren; `HashOf("abc")` en hex es el vector conocido `ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad`.
- `ProjectApprovalTokensTests.AMalformedTokenIsNotWellFormed`: `null`, vacío, 42 y 44 caracteres, con `+`, `/`, `=` o espacio.

RED: no compila. Cambio: `ProjectApprovalLink.cs`, `ProjectApprovalTokens.cs`, `Quotation.EnsureProjectSendable`/`SendProject`/
`RevertProjectSend`, `ProjectErrors` nuevos. Commit `feat(quotations): send a project quotation and keep a revocable approval link`.

**Tarea 1.2: la tabla.** Primero:

- `ProjectQuotationsMigrationTests.TheApprovalLinksMigrationOnlyCreatesItsTable`: migra hasta `AddProjectQuotationApproval`, siembra una
  cotización vieja y una con plan, migra al final → filas de `quotations.quotations` idénticas (mismo `snapshot` SQL que las de precio y
  aprobación), la tabla `project_approval_links` existe con sus columnas y nulabilidad, `IX_project_approval_links_token_hash` es único y
  la FK borra en cascada.
- Integración `SendProjectQuotationApiTests.TheLinkIsFoundOnlyByItsHashWithinItsTenant` (repositorio real contra Postgres): un enlace
  agregado se encuentra por `(tenant, hash)` y no por `(otroTenant, hash)` ni por otro hash.
- La prueba existente del catálogo de tablas con `tenant_id` del purgador se pone roja sola hasta declarar la tabla.

RED: la tabla no existe. Cambio: mapeo en `QuotationsDbContext`, repositorio, migración `AddProjectApprovalLinks` con el factory de
diseño, snapshot regenerado, purgador. **Revisar el `Up`** (sólo `CreateTable` e índices). Commit
`feat(quotations): store project approval links by token hash`.

Cierre del bloque: build, unitarias de Quotations, `ProjectQuotationsMigrationTests` completa; revisión del bloque.

### Bloque 2 — Envío por correo (CA-1, CA-3, CA-6)

**Tarea 2.1: correo, URL, logo y auditoría de sistema (unitarias).** Primero:

- `ProjectQuotationEmailTemplateTests.TheEmailCarriesTheEscapedLinkAndTutea`: con un proyecto `"Portal <b>&"` y la URL
  `https://app.example.com/cotizacion/acme?token=abc_DEF-123`: el HTML trae `href="https://app.example.com/cotizacion/acme?token=abc_DEF-123"`
  y el nombre escapado (`&lt;b&gt;&amp;`); el asunto es «Acme te envía la cotización COT-000123» y no trae la URL; `es-ES` dice
  «presupuesto»; `es-419`, «cotización».
- `AccountLinks` (en la misma clase o la suya): `ProjectQuotationApproval("http://localhost:3002/", "acme", "a+b")` =
  `http://localhost:3002/cotizacion/acme?token=a%2Bb`.
- `ProjectQuotationEmailSenderTests.AChannelFailureIsFailedAndLogsOnlyTheExceptionType`: el canal lanza `HttpRequestException` con la
  dirección en el mensaje → `Failed`; el log tiene `HttpRequestException` y no la dirección ni la URL. Y `ATimeoutIsFailedToo`
  (`TaskCanceledException` con `CancellationToken.None`).
- `ProjectQuotationActionsTests.SendIsOfferedInReadyAndSentToWhoManages`: `Send` con `canManage` en `Draft`/`Ready` y en `Sent`; no en
  `Pricing`, `Approved`, ni sin `canManage`; `Update` y `Void` también en `Sent`.

RED: no compila. Cambio: plantilla, `AccountLinks.ProjectQuotationApproval`, puertos y adaptadores (`ProjectQuotationEmailSender`,
`ProjectApprovalUrls`, `ProjectQuotationBranding` + helper extraído de `SupportTenantBranding`), `PublishBySystem`, acciones. Commit
`feat(quotations): email template and adapters for a project quotation`.

**Tarea 2.2: `POST …/send` (integración).** Primero, en `SendProjectQuotationApiTests` (`IClassFixture<SharedQuotationsHost>`, cotización
en `Ready` como `ProjectApprovalApiTests`, cliente con correo de seed `cliente-<guid>@example.com`, canal de correo doble):

- `SendingEmailsALinkThatOpensTheSentVersion` (CA-1): 200, `status: "Sent"`, `sentAt`, `ETag` = versión +1, `allowedActions` con `Send`,
  `Approve`, `Update` y `Void`; el canal recibió **un** correo a esa dirección cuyo texto trae `{AppBaseUrl}/cotizacion/{slug}?token=<43>`;
  ese token en `POST /public/projects/{slug}/quotation/lookup` → 200 `state: "Open"` con `quotation.version` igual al `ETag`; historial
  `[…, "MarkedReady", "Sent"]`, auditoría `quotation.project.sent`, un `quotations.quotation.sent.v1` en el outbox. Evidencia
  `projects_quotation_sent.json`.
- `ResendingChangesTheLinkAndClosesTheOldOne` (CA-1): reenviar → otro token; el viejo → 409 `quotation.approval.closed`, el nuevo → 200;
  la fila vieja tiene `revoked_at`; historial `Resent`, auditoría `quotation.project.resent`. Evidencia `projects_quotation_resent.json`.
- `WithoutACustomerEmailIs422`: cliente sin correo → 422 `quotation.project.customer_email_required`; ningún correo, versión igual, sin
  enlace, sin lease tomado (otro envío tras ponerle correo → 200). Evidencia `projects_quotation_send_email_required.json`.
- `ARejectedEmailGoesBackRevokesTheLinkAndCanBeRetried` (CA-3): el canal falla una vez → 502 `quotation.project.email_failed`; la
  cotización vuelve a `Draft` con `sentAt` nulo, versión = la de antes +2; el token que alcanzó a salir en el correo fallido → 409
  (revocado); historial termina en `SendFailed`; **ningún** `sent.v1` en el outbox; el reintento → 200 `Sent`. Lo mismo desde una `Sent`:
  queda `Sent` con su `sentAt` anterior. Evidencia `projects_quotation_send_email_failed.json`.
- `AnAcceptedEmailWhoseEventIsNotSavedIsUnrecorded`: `SaveFailure.FailWhenSaving` sobre el `sent.v1` → 422 `quotation.send.unrecorded`; la
  cotización sigue `Sent` y su enlace abre.
- `TwoSendsAtOnceSendOneEmail`: con el canal retenido, el segundo `POST` → 409 `quotation.send.in_progress`; al soltar, un solo correo y una
  sola subida de versión. Evidencia `projects_quotation_send_in_progress.json`.
- `SendingNeedsIfMatchReadyAndWhoManages`: sin `If-Match` → 428; versión vieja → 412; en `Pricing` → 422 `stage_invalid`; aprobada o anulada
  → 422 `not_editable`; con huecos → 422 `pricing_incomplete` con `missing`; el estimador → 403; `projects` apagado → 403
  `tenancy.module_not_enabled`; otro tenant en la ruta → 403. Evidencia `projects_quotation_send_stage_invalid.json` (la de `Pricing`).

RED: 404/405 (la ruta no existe). Cambio: `SendProjectQuotation.cs`, `ProjectQuotationDto.SentAt` y composer, `QuotationChangeSummary`,
`QuotationSendStage.Email`, endpoint `SendAsync` (`QuotationsIfMatch.Require`, `Ok` con `ETag`), registro y doble del canal en el
harness. Commit `feat(quotations): email a project quotation with its approval link`.

Cierre del bloque: `SendProjectQuotationApiTests` completa y `ProjectApprovalApiTests` (las acciones cambiaron); revisión del bloque.

### Bloque 3 — Página pública y aprobación del cliente (CA-1, CA-2, CA-4, CA-5, CA-6)

**Tarea 3.1: consulta y aprobación públicas (integración).** Primero, en `PublicProjectApprovalApiTests` (cliente anónimo; cada prueba envía
su cotización y saca el token del correo recordado):

- `TheLookupCarriesOnlyTheClientView` (CA-5): 200 `state: "Open"`, `tenantName`, `logoUrl`, `quotation` con fases, hitos 40/30/30
  (literales de `ProjectPricingApiTests.FortyThirtyThirtyCarriesTheVatOfEachMilestone`) y `approval: null`; el JSON no tiene las claves
  `rates`, `suggested`, `suggestedTotal`, `comments`, `clientRequest`, `estimatorMemberId`, `recordedBy`, `channel` ni `serviceTypeId`, ni
  el texto de lo que pidió el cliente, la tarifa sembrada (`120000`) ni el texto de un comentario sembrado; `Cache-Control: no-store`.
  Evidencia `projects_public_quotation_lookup.json`.
- `TheClientApprovesWithAndWithoutTheOptionalPhase`: `approve` con `[]` → 200 `state: "Approved"`, `approval.approvedOn` = hoy en Bogotá;
  en la consola `approval.channel == "Link"`, `recordedBy` nulo, hitos congelados 532.000/399.000/399.000 de IVA, historial `Approved`
  «Aprobada por el cliente (enlace).», auditoría `quotation.project.approved` con `actor_type = 'System'` y un `approved.v1`. Otra
  cotización con `[Mobile]` → cuatro hitos, el último de «App móvil» por 9.500.000 e IVA 0, `total` 78.830.000. Evidencias
  `projects_public_quotation_approved.json` y `projects_public_quotation_approved_with_optional_phase.json`.
- `ApprovingTwiceReturnsTheApproved` (CA-4): segundo `approve` (con otras fases) → 200 con la misma aprobación; un solo historial
  `Approved`, una auditoría, un evento; `lookup` → `state: "Approved"`. Evidencia `projects_public_quotation_approve_twice.json`.
- `TwoPublicApprovalsAtOnceLeaveOne` (CA-4): dos `approve` con `Task.WhenAll` → los dos 200 con la misma aprobación, un solo evento.
- `APublicApprovalAgainstAManualOneLeavesOne` (CA-4): manual primero → `approve` público 409 `quotation.approval.closed` (evidencia
  `projects_public_quotation_closed_by_manual.json`); carrera manual + pública con `Task.WhenAll` → exactamente una aprobación, un evento,
  y el perdedor ve 412 (consola) o 409 (pública).
- `EditingVoidingOrExpiringClosesTheOpenPage` (CA-1): con el `lookup` ya hecho, `PUT /projects/quotations/{id}` (otro nombre) → `lookup` y
  `approve` 409 y la cotización sigue `Sent` sin aprobación; en otra, `POST …/void` → 409; en otra, `valid_until` pasado por SQL y el barrido
  (`IQuotationExpirationProcessor.ExpirePastDueQuotationsAsync`) → 409. Evidencia `projects_public_quotation_closed.json` (tras editar).
- `EveryUnknownTokenIsTheSame404` (CA-2): en `lookup` y en `approve`: token mal formado (42 caracteres), bien formado inexistente, el de
  otra empresa contra este slug, este token contra el slug de otra empresa, slug inexistente, empresa inactiva y `projects` apagado → 404
  `quotation.approval.not_found` con el mismo cuerpo salvo `traceId`. Evidencia `projects_public_quotation_not_found.json`.
- `AnUnknownOrRequiredPhaseIs422`: id de fase obligatoria, de otra cotización, `Guid.Empty`, repetido o lista nula → 422 `validation.failed`
  con `errors.acceptedOptionalPhaseIds`; nada cambia (versión igual, enlace abierto). Evidencia `projects_public_quotation_phase_invalid.json`.
- `TheLimiterAnswers429PerIp`: con su propia IP de visitante, 31 `lookup` → el último 429 con `Retry-After` y `no-store`; 11 `approve` → 429;
  otra IP pasa.

RED: 404 de ruta (el grupo no existe). Cambio: `ProjectPublicResolver`, `PublicProjectApproval.cs`, DTOs, validador (con la regla
extraída) y helper de fases compartido con el manual, `PublicProjectQuotationEndpoints`, `ProjectPublicPaths` y sus tres usos, políticas
del limitador, `Map` en `Program.cs`, registro, snapshot de `ValidationErrorKeys`. Commit
`feat(quotations): let the client approve a project quotation from its link`.

**Tarea 3.2: superficie y secreto.** Primero:

- `ProjectPublicPathsTests.ThePrefixMatchesThePublicGroup` (Bootstrapper.UnitTests): `ProjectPublicPaths.Prefix` es el `GroupPattern` hasta
  `{tenantSlug}`; `/api/v1/public/projectsx/…` y `/API/v1/public/projects/…` no entran.
- `PublicProjectApprovalApiTests.ThePublicRoutesNeedNoSessionAndIgnoreTheCookieWithRealAuth` (host con autenticación real, como
  `SupportPublicRealAuthHost`): con `X-Qep-Client: web` y sin cookie → 200; con la cookie de una sesión de otra empresa → la misma respuesta;
  sin `X-Qep-Client` → 403 de CSRF (la defensa sigue puesta, D-6).
- `SendProjectQuotationApiTests.TheTokenIsNowhereButInTheEmail` (CA-6), con los logs del host capturados en `Trace`: tras enviar, consultar
  y aprobar, el token no aparece en ninguna línea de log, en `payload` de `platform.outbox_messages` (el outbox de Quotations), en `audit.entries` (`changed_fields`,
  `action`, `resource_id`), en `quotations.quotation_history`, ni en el texto de ninguna columna de `project_approval_links`; y
  `token_hash` = SHA-256 del token. **Es la prueba que ejerce que el token no se filtra** a logs, outbox ni auditoría.

RED: la prueba del prefijo no compila; la de logs falla si algún camino nuevo loguea el cuerpo. Cambio: lo que haga falta para que pasen
(si algo filtra el token, se corrige la fuente, nunca se relaja la prueba). Commit `test(quotations): public approval surface and token secrecy`.

**Tarea 3.3: reglas, glosario y README.** Sin prueba (documentación): `.claude/rules/quotations-pos-catalog.md` (regla del enlace con los
nombres de las pruebas que la amarran), `docs/glosario.md` (**Enlace de aprobación** (`ProjectApprovalLink`): dirección secreta con que el
cliente lee y aprueba la versión que se le envió) y `README.md`. Commit `docs: rules and routes for sending a project quotation`.

Cierre del bloque: `PublicProjectApprovalApiTests` y `SendProjectQuotationApiTests` completas, unitarias de Bootstrapper y Notifications,
build de `src/Api`. Revisión fuerte de toda la rama (subagente de sólo lectura) una vez, al final; `security-review` (CA-7) antes del merge.

### Cobertura de criterios

| Criterio | Pruebas |
| --- | --- |
| CA-1 | 1.1 `ALinkOpensOnlyTheSentVersionItWasIssuedFor`; 2.2 `SendingEmailsALinkThatOpensTheSentVersion`, `ResendingChangesTheLinkAndClosesTheOldOne`; 3.1 `EditingVoidingOrExpiringClosesTheOpenPage`, `APublicApprovalAgainstAManualOneLeavesOne` |
| CA-2 | 3.1 `EveryUnknownTokenIsTheSame404` |
| CA-3 | 1.1 `RevertingASendRestoresStatusAndSentAt`; 2.2 `ARejectedEmailGoesBackRevokesTheLinkAndCanBeRetried` |
| CA-4 | 1.1 `TheLinkThatApprovedKeepsShowingTheApproval`; 3.1 `ApprovingTwiceReturnsTheApproved`, `TwoPublicApprovalsAtOnceLeaveOne`, `APublicApprovalAgainstAManualOneLeavesOne` |
| CA-5 | 3.1 `TheLookupCarriesOnlyTheClientView` |
| CA-6 | 1.1 `ATokenIs43Base64UrlCharactersAndItsHashIsSha256`; 2.1 `AChannelFailureIsFailedAndLogsOnlyTheExceptionType`; 3.2 `TheTokenIsNowhereButInTheEmail` |
| CA-7 | `security-review` de la sesión que cierra, con su resultado en el comentario de cierre |
| Contrato | `SendingNeedsIfMatchReadyAndWhoManages`, `WithoutACustomerEmailIs422`, `TwoSendsAtOnceSendOneEmail`, `AnAcceptedEmailWhoseEventIsNotSavedIsUnrecorded`, `AnUnknownOrRequiredPhaseIs422`, `TheLimiterAnswers429PerIp`, `ThePublicRoutesNeedNoSessionAndIgnoreTheCookieWithRealAuth` |

Archivos de evidencia esperados (todos en `TestResults/evidencia/`): `projects_quotation_sent.json`, `projects_quotation_resent.json`,
`projects_quotation_send_email_required.json`, `projects_quotation_send_email_failed.json`, `projects_quotation_send_in_progress.json`,
`projects_quotation_send_stage_invalid.json`, `projects_public_quotation_lookup.json`, `projects_public_quotation_approved.json`,
`projects_public_quotation_approved_with_optional_phase.json`, `projects_public_quotation_approve_twice.json`,
`projects_public_quotation_closed_by_manual.json`, `projects_public_quotation_closed.json`, `projects_public_quotation_not_found.json`,
`projects_public_quotation_phase_invalid.json`.

Al cerrar: la sesión comenta en https://trello.com/c/VCP01XEi (o crea la tarjeta `[frontend]`) el contrato final: las tres rutas, los
cuerpos, `PublicProjectQuotationDto`, `state`, `Send`/`Update`/`Void` en `allowedActions`, `sentAt`, los errores (404, 409, 422, 428, 412,
409 `send.in_progress`, 422 `send.unrecorded`, 502, 429), `X-Qep-Client` en la página pública y el cuidado del token en la URL.

## 7. Atajos prohibidos

- Evidencia tomada a mano (un `curl`, un Postman o un `.json` escrito por el agente): la deja la prueba con `ApiEvidence`.
- Datos reales en una captura o un `.json`: sólo datos de seed del harness y textos inventados; ningún `.json` con el correo enviado.
- Guardar el token en claro (o cifrado reversible, o en una columna «para depurar»), o ponerlo en la respuesta de `send`, en un evento,
  en la auditoría, en el historial, en un mensaje de excepción o en un log (ni a nivel `Debug`/`Trace`).
- Pasar el token por una ruta o query de la API: va en el cuerpo.
- Comparar el token (o su hash) en memoria con `==`/`SequenceEqual`: se busca por hash en la base; si hace falta comparar,
  `CryptographicOperations.FixedTimeEquals`.
- 404 distintos por causa (otro código, otro mensaje, otro cuerpo, o un 403/410/422 para un token ajeno o mal formado), o un 409 que diga
  por qué se cerró: todo sale de un solo método.
- Validar el token con FluentValidation (daría un 422 que distingue «mal formado» de «no existe»).
- Resolver el tenant del lado público desde la sesión o el `IExecutionContext`, o tratar «sin fila de módulos» como prendido.
- Revocar el enlace a mano en cada handler en vez del cierre por versión (D-2), o dejar abierto un enlace porque «nadie lo revocó».
- Mandar el correo por el outbox o antes del guardado A; publicar `sent.v1` en el guardado A; tragar la falla del revert sin revocar el
  enlace ni anotar la falla.
- Reutilizar `Quotation.Send` o relajar `EnsureSendable`/`EnsureProjectComplete` para que acepte cotizaciones con plan.
- Abrir la excepción de CSRF para el prefijo, o una política CORS con comodín para la página.
- Copiar la lógica del logo de `SupportTenantBranding`, la regla de fases de `ApproveProjectQuotationValidator` o la comprobación de fases
  opcionales del handler manual: se extraen y se comparten.
- Armar el 404, el 409, el 412 o el 502 a mano en el handler o el endpoint, o capturar `DbUpdateConcurrencyException` fuera de
  `QuotationsUnitOfWork`.
- Comprobar las carreras sólo con el `If-Match` (sin `Task.WhenAll`) o sólo por el status HTTP sin contar historial, auditoría y eventos.
- Un `UPDATE`, `DELETE` o relleno en el `Up` de `AddProjectApprovalLinks`.
- Probar el hash con el valor que calcula la misma función (`HashOf` contra `HashOf`): el esperado es el vector conocido de SHA-256.
- Simular el repositorio, el `DbContext`, `PublicProjectApprovals` o el resolver en las pruebas de integración: dobles sólo en los bordes
  (`IEmailChannel`, reloj de la empresa), como las pruebas vecinas.
- Editar `.cs` con `Set-Content`/`Out-File`; `dotnet build | tail` como build verde; `dotnet format` sobre archivos que no tocaste.

## 8. Lo que queda al criterio del implementador

- El nombre y la forma del helper extraído del logo y del helper de fases opcionales, y en qué archivo viven.
- La forma de `ProjectApprovalLinkRepository` (métodos con o sin rastreo; si la relectura tras la carrera usa `FindUntrackedAsync` o un
  método propio), siempre con `tenantId` en cada método.
- Cómo retiene y hace fallar el doble del canal de correo (`Hold`/`Release`, `FailNext`) y cómo captura los logs en `Trace` en el harness
  de Quotations.
- Los textos en español de los mensajes (tuteo, español colombiano), del correo y del historial, salvo lo fijado en D-8 y D-4.
- El orden de las propiedades nuevas en los records, siempre que `ProjectQuotationDto.SentAt` vaya al final con default `null`.
- Si `TheLinkIsFoundOnlyByItsHashWithinItsTenant` vive en `SendProjectQuotationApiTests` o en una clase propia de persistencia.

Decisiones abiertas: editar el precio o el alcance de una cotización ya enviada. El spec base §4 dice «Editar una ya enviada la devuelve a
`Draft`, conserva la etapa y revoca su enlace», pero el código de hoy no tiene ese camino: precio, vista del cliente y devolver a estimación
exigen `Draft` (`stage_invalid` en `Sent`) y la cabecera edita una `Sent` sin cambiarle el estado. Este spec sigue al código: la cabecera
edita y cierra el enlace por versión, y una enviada se aprueba, se reenvía o se anula, pero su precio no se cambia. Si el owner quiere que
editar una enviada la devuelva a borrador, es otra tarjeta. No bloquea esta.
