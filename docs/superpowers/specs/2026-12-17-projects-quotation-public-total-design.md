# Cotización de proyecto: total público con fases opcionales y correo del cliente en el detalle

Tarjeta 529 — `[backend] Cotización de proyecto: total público con fases opcionales y correo del cliente en el detalle`. Rama
`feature/projects-quotation-public-total`, parte de `develop` `02626a5ce` (ya trae el paso compartido de la tarjeta 528).

## 1. Qué y por qué

Pedido de la tarjeta, literal:

> Qué y por qué. La página pública de aprobación (frontend) necesita el total que resulta al marcar fases opcionales, y la consola
> necesita saber a qué correo se envía. Hoy el contrato no lo trae y el frontend no puede calcularlo en el navegador. Viene de
> https://trello.com/c/VCP01XEi. Necesidad: https://trello.com/c/UvP1xZpE.
>
> Contrato (propuesto; verificado contra develop 8098c2576, con merges 389556065 envío y 23b6f18e5 token en #token=):
> - A. POST /api/v1/public/projects/{tenantSlug}/quotation/preview { token, acceptedOptionalPhaseIds[] } → { totals } con la misma
>   forma de totals de pricing/preview (con IVA). No escribe. Mismas reglas que lookup: sin sesión, X-Qep-Client, límite por IP (429),
>   Cache-Control: no-store.
> - Errores de A: 404 quotation.approval.not_found; 409 quotation.approval.closed (también vigencia vencida); 422 validation.failed en
>   acceptedOptionalPhaseIds.
> - B. ProjectQuotationDto (detalle de la consola) suma CustomerEmail: string? (nulo si el cliente no tiene correo).
> - C (opcional). La respuesta pública de lookup suma el formato regional del tenant (moneda, separadores, patrón de fecha, zona),
>   porque la página no tiene sesión y hoy formatea con los defaults colombianos.
> - Lo que no cambia: send, lookup, approve, sus errores y el token en #token=.
>
> Requisitos: el frontend tolera un backend viejo. Backend primero.
> Decisiones pendientes del owner: ninguna. Recomendación: una sola tarjeta con A y B; C sólo si cuesta poco.

Prototipo: ninguno (sin pantalla en backend)
Necesidad: https://trello.com/c/UvP1xZpE
Evidencia: API

Criterios de aceptación:

1. **CA-1.** `POST /api/v1/public/projects/{tenantSlug}/quotation/preview` con `{ token, acceptedOptionalPhaseIds }` responde `200`
   con `{ totals }`, donde `totals` tiene la forma de `quotation.totals` de la página pública (`ProjectClientTotalsDto`: `base`, `tax`,
   `total`, `totalWithOptional`), calculado con lo que se congelaría al aprobar por el enlace con esa selección. Con la fase opcional
   «App móvil» del prototipo: `base` 77.500.000, `tax` 1.330.000, `total` 78.830.000; sin opcionales: 68.000.000, 1.330.000 y
   69.330.000.
2. **CA-2.** El total de la vista previa pública es exactamente el que queda al aprobar por el enlace con la misma selección: una
   prueba compara `totals` con `quotation.totals` de la respuesta de `POST …/quotation/approve`.
3. **CA-3.** La vista previa pública no escribe: después de llamarla la cotización sigue `Sent` con la misma versión, sin
   `ProjectApproval`, sin entrada `Approved` en el historial, sin auditoría ni evento `quotations.project-quotation.approved.v1`, y
   `lookup` sigue respondiendo `state: Open`.
4. **CA-4.** Errores de la vista previa pública, en este orden: `404 quotation.approval.not_found` por las mismas causas y con el
   mismo cuerpo que `lookup` (token mal formado o inexistente, de otra empresa, empresa inactiva o sin `projects`); `409
   quotation.approval.closed` si el enlace no está abierto (editada, reenviada, anulada, aprobada por cualquier vía) o la vigencia ya
   pasó; `422 validation.failed` con el mapa `errors` cuya única clave es `acceptedOptionalPhaseIds` (lista que falta, id vacío,
   repetido, fase obligatoria o de otra cotización).
5. **CA-5.** La vista previa pública va sin sesión, exige `X-Qep-Client` (sin él, el `403` de CSRF con la autenticación real),
   responde `Cache-Control: no-store` en toda respuesta (también 404, 409 y 429) y tiene su propio limitador por IP del visitante:
   60 por minuto, `429` con `Retry-After` al pasarse, y otra IP sigue con su cupo.
6. **CA-6.** La vista previa pública nunca trae tarifas, sugerido, roles, comentarios, lo que pidió el cliente ni el token: la
   respuesta no tiene ninguna de las claves que `PublicProjectApprovalApiTests.ForbiddenKeys` prohíbe.
7. **CA-7.** `GET /api/v1/tenants/{tenantId}/projects/quotations/{id}` suma `customerEmail`: el correo de la ficha del cliente, o
   `null` si no tiene (también si es sólo espacios, la misma regla con la que `send` responde `422
   quotation.project.customer_email_required`). Viaja a todo lector del detalle, como `clientName`. Ninguna otra respuesta de
   `ProjectQuotationDto` pierde campos.
8. **CA-8.** `lookup` y `approve` públicos suman `regional: { timeZone, dateFormat, numberFormat } | null`, el formato regional del
   tenant leído de `ITenantDirectory.GetRegionalSettingsAsync`; `null` sólo si el tenant no tiene fila. Con el tenant en
   `1,234.56` y `MM/dd/yyyy`, `lookup` los devuelve tal cual.
9. **CA-9.** `send`, `lookup`, `approve`, sus errores, sus límites y el token en `#token=` no cambian (las pruebas que ya existen
   siguen en verde sin tocar sus aserciones).

## 2. Diseño

Todo vive en el módulo Quotations; la ruta pública ya existe como grupo y sólo suma una.

**A. Vista previa pública.**

- **Api** — `PublicProjectQuotationEndpoints` (`Modules.Quotations.Api`) suma `group.MapPost("/quotation/preview", PreviewAsync)`
  con `RequireRateLimiting(previewPolicy)`, `Accepts<PublicProjectPreviewRequest>`, `Produces<PublicProjectQuotationPreviewDto>` y
  los `ProducesProblem` 400, 404, 409, 413, 422 y 429. `MapPublicProjectQuotationEndpoints` recibe un tercer parámetro
  `previewPolicy` (con su `ThrowIfNullOrWhiteSpace`). El grupo ya pone `AllowAnonymous`, el tope de 16 KB y vive bajo
  `ProjectPublicPaths.Prefix`, así que `BuyerNoStoreMiddleware` le pone `no-store` sin código nuevo y la defensa CSRF sigue igual.
  El handler del endpoint arma la query y llama `dispatcher.QueryAsync`, como `LookupAsync`.
- **Api (host)** — `RateLimiterPolicies.ProjectPublicPreview = "project-public-preview"` en `src/Api/RateLimiterPolicies.cs` y su
  `options.AddPolicy` en `src/Api/Program.cs`, calco de `ProjectPublicLookup` (ventana fija, cubeta `RemoteIpAddress`, 60 por
  minuto, `QueueLimit = 0`). Va aparte y no comparte la de consultar porque la página llama la vista previa en cada casilla que el
  cliente marca o desmarca: con la cubeta de `lookup` (30) unos cuantos cambios la dejarían sin poder recargar. `Program.cs` pasa la
  política nueva a `MapPublicProjectQuotationEndpoints`.
- **Application, contrato** — en `PublicProjectQuotationDtos.cs`: `PublicProjectPreviewRequest(string? Token,
  IReadOnlyList<Guid>? AcceptedOptionalPhaseIds)` y `PublicProjectQuotationPreviewDto(ProjectClientTotalsDto Totals)`, con la nota
  BFF del motivo (abajo). En `PublicProjectApproval.cs`: `PreviewPublicProjectQuotationQuery(string? TenantSlug, string? Token,
  IReadOnlyList<Guid>? AcceptedOptionalPhaseIds) : IQuery<PublicProjectQuotationPreviewDto>` y
  `PreviewPublicProjectQuotationValidator : AbstractValidator<PreviewPublicProjectQuotationQuery>` con
  `RuleFor(q => q.AcceptedOptionalPhaseIds).MustBeTheAcceptedOptionalPhases()`, la misma regla que el validador de aprobar por el
  enlace. El token no se valida: mal formado es el 404 uniforme.
- **Application, paso compartido** — hoy `ApprovePublicProjectQuotationHandler` hace en línea «abierto o 409 → vigencia o 409 →
  validador → fases opcionales → `ApproveProject(hoy, Link, aceptadas, recordedBy: null, ahora)`». La vista previa necesita la misma
  secuencia, así que se parte en dos métodos de `PublicProjectApprovals`, con el mismo criterio con que la tarjeta 528 sacó
  `ProjectApprovalApplication` para la aprobación a mano:
  - `public async Task<TenantCalendar> EnsureOpenAsync(ProjectPublicTenant tenant, ProjectApprovalLink link, Quotation quotation,
    CancellationToken)`: `!link.IsOpenFor(quotation)` → `Closed()`; luego `EnsureStillValidAsync` y devuelve el calendario.
  - `internal static DateTimeOffset ApplyLinkApproval(Quotation quotation, IReadOnlyList<Guid> acceptedOptionalPhaseIds,
    TenantCalendar calendar)`: `ProjectAcceptedPhases.EnsureOptionalOf` y `quotation.ApproveProject(calendar.Today,
    ProjectApprovalChannel.Link, accepted, recordedBy: null, calendar.UtcNow)`; devuelve `calendar.UtcNow`.

  El validador queda entre los dos en los dos handlers, así que el orden de errores de `approve` no cambia (409 de vigencia antes que
  422 de campo, CA-9). `ApprovePublicProjectQuotationHandler` conserva su «si este enlace ya aprobó, devuelve la aprobada» antes de
  `EnsureOpenAsync`, y todo lo que sólo hace aprobar (`MarkApproved`, historial, evento, auditoría, guardado y relectura por
  concurrencia).
  No se reutiliza `ProjectApprovalApplication.ApplyAsync`: resuelve quién registra con `QuotationAdvisorResolver` sobre la sesión, y
  la página pública no tiene sesión ni persona (`recordedBy: null`).
- **Application, handler** — `PreviewPublicProjectQuotationHandler(PublicProjectApprovals approvals,
  IValidator<PreviewPublicProjectQuotationQuery> validator) : IQueryHandler<…>`: `FindSettledAsync(…, tracked: false)` (sin rastreo:
  el agregado se aprueba en memoria y nada puede quedar en el change tracker, como `PreviewProjectApprovalHandler`) →
  `EnsureOpenAsync` → `validator.ValidateAndThrowAsync` → `ApplyLinkApproval` → `new
  PublicProjectQuotationPreviewDto(ProjectClientView.Build(quotation, tenant.Name, customerName: null).Totals)`. No llama
  `ComposeAsync`: con la cotización ya `Approved` en memoria y el enlace sin marcar, `ComposeAsync` respondería 409. Sin
  `SaveChangesAsync`, historial, auditoría ni evento. Un enlace que ya aprobó cae en `EnsureOpenAsync` como 409: la página en
  `state: Approved` no ofrece casillas, así que no hay un total que calcular.
- **Composición** — `services.AddScoped<IQueryHandler<PreviewPublicProjectQuotationQuery, PublicProjectQuotationPreviewDto>,
  PreviewPublicProjectQuotationHandler>()` en `QuotationsRegistration`, junto a los de `lookup` y `approve`. El validador entra con
  el `AddValidatorsFromAssemblyContaining` que ya existe.
- **Tenant y errores** — el tenant sale del slug (`ProjectPublicResolver.ServedTenantAsync`, falla cerrado) y el enlace y la
  cotización se buscan por `tenant.TenantId` (`FindUntrackedByTokenHashAsync`, `FindUntrackedAsync`): es la doble capa de esta
  superficie, que no tiene `{tenantId}` en la ruta ni permiso. No hay permiso ni política de autorización nueva (la regla de «dos
  mitades» no aplica). Ningún status se arma en el handler: 404 sale de `ProjectPublicResolver.ApprovalNotFound()`, 409 de
  `ResourceConflictException`, 422 de `ValidationException` (con el mapa `errors`), todos por `ApiExceptionHandler`.

**Desviación del contrato propuesto (se registra en el cierre).** La tarjeta pide `totals` «con la misma forma de totals de
pricing/preview». Esa forma es `ProjectPricingTotalsDto`, que trae `suggested` (el sugerido de las tarifas) y la partición
`taxableBase`/`exemptBase`. La regla del repo dice que la vista del cliente nunca trae sugerido ni tarifas
(`.claude/rules/quotations-pos-catalog.md`, «La vista del cliente y el PDF nunca traen tarifas, sugerido…»), y la página pública ya
dibuja `quotation.totals` con la forma `ProjectClientTotalsDto` (`base`, `tax`, `total`, `totalWithOptional`). La vista previa devuelve
esa: el frontend reemplaza un objeto por otro de la misma forma y nada interno sale a un visitante anónimo. Los montos son los mismos
que daría `pricing/preview` en esos cuatro campos.

**B. Correo del cliente en el detalle.** `ProjectQuotationDto` suma `string? CustomerEmail = null` al final (parámetro con default,
como `EstimationTaskId`, `Approval` y `SentAt`), con su nota BFF: la consola muestra a qué correo saldrá el envío y avisa antes de
«Enviar» si falta, en vez de enterarse por el 422. `ProjectQuotationComposer.ComposeAsync` sigue resolviendo `ClientName` con
`FindNamesAsync` (no cambia) y suma `customers.FindAsync(tenantId, quotation.ClientId)` para el correo
(`QuotationCustomerRef.Email`), normalizado a `null` si es nulo o sólo espacios con `string.IsNullOrWhiteSpace`, la misma condición
de `SendProjectQuotationHandler`. Viaja a todo lector: el detalle ya muestra el cliente a quien tiene `projects.read`.
`ComposeRowsAsync` (la lista) no cambia.

**C. Formato regional en la página pública (incluido).** Cuesta tres piezas que ya existen: `PublicProjectApprovals` ya recibe
`ITenantDirectory`, `GetRegionalSettingsAsync` es la misma lectura que usan `/auth/me` y la tienda pública
(`Bootstrapper/StoreTenantLookup.cs` → `StoreRegionalFormat`), y las pruebas ya tienen
`QuotationsApiHarness.SetTenantRegionalFormatAsync`. Se suma `PublicProjectRegionalFormatDto(string TimeZone, string DateFormat,
string NumberFormat)` y `PublicProjectQuotationDto` gana `PublicProjectRegionalFormatDto? Regional = null` al final;
`PublicProjectApprovals.ComposeAsync` lo llena. Como `approve` devuelve el mismo DTO, también lo trae (aditivo). **No** lleva la moneda
por defecto del tenant: la del documento ya viaja en `quotation.currency`, y la por defecto sería la equivocada en una cotización en
USD. `null` sólo sin fila (el tenant simulado del stub): la página cae a sus defaults.

**Alternativas descartadas.**

- *Camino corto: copiar en el handler nuevo la secuencia de `ApprovePublicProjectQuotationHandler`.* Duplica la regla de qué se
  congela, que es justo lo que la tarjeta 528 retiró en la aprobación a mano; dos copias divergen y la vista previa deja de coincidir
  con lo que se aprueba sin que nada se ponga rojo. Atajo sin aprobar.
- *Reutilizar `PreviewProjectApprovalHandler` o `ProjectApprovalApplication`.* Exigen sesión, gestor y membresía; la página no
  tiene ninguno.
- *Devolver `ProjectPlanPricingDto` o `ProjectPricingTotalsDto`.* Saca tarifas o sugerido a un anónimo (rompe la regla de la vista
  del cliente).
- *Calcular el total en el navegador.* Lo descarta la tarjeta y el BFF del repo: el IVA por fase se reparte con
  `ProjectPricingMath.Distribute` y el frontend no conoce esa regla.
- *Compartir la política de `lookup`.* Ver arriba: la cubeta de 30 se agota marcando casillas.
- *Gatear `customerEmail` a `projects.manage` como `pricing`.* El correo es dato del cliente, no del precio, y quien lee el detalle
  ya ve el cliente.

## 3. Código a imitar

| Pieza nueva | Archivo que hace lo mismo |
| --- | --- |
| Ruta `POST /quotation/preview` y su handler de endpoint | `src/Modules/Quotations/Modules.Quotations.Api/PublicProjectQuotationEndpoints.cs` (`LookupAsync`) |
| Política `ProjectPublicPreview` | `src/Api/Program.cs` (`RateLimiterPolicies.ProjectPublicLookup`) y `src/Api/RateLimiterPolicies.cs` |
| `PreviewPublicProjectQuotationQuery` y su handler | `src/Modules/Quotations/Modules.Quotations.Application/PreviewProjectApproval.cs` (aprobar en memoria, sin rastreo, sin guardar) y `LookupPublicProjectQuotationHandler` en `PublicProjectApproval.cs` |
| `PreviewPublicProjectQuotationValidator` | `ApprovePublicProjectQuotationValidator` en `PublicProjectApproval.cs` |
| `EnsureOpenAsync` / `ApplyLinkApproval` (paso compartido) | `src/Modules/Quotations/Modules.Quotations.Application/ProjectApprovalApplication.cs` |
| `PublicProjectQuotationPreviewDto`, `PublicProjectPreviewRequest`, `PublicProjectRegionalFormatDto` | `src/Modules/Quotations/Modules.Quotations.Application/PublicProjectQuotationDtos.cs` y `StoreRegionalFormat` en `src/Modules/Store/Modules.Store.Application/IStoreTenantLookup.cs` |
| `CustomerEmail` en el detalle | `ClientName` y `SentAt` en `ProjectQuotationComposer.ComposeAsync`; la lectura del correo en `SendProjectQuotation.cs` |
| Registro DI | `src/Bootstrapper/Registration/QuotationsRegistration.cs` (líneas de `LookupPublicProjectQuotationQuery`) |
| Pruebas públicas | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/PublicProjectApprovalApiTests.cs` |
| Prueba de vista previa igual a lo aprobado | `ProjectApprovalPreviewApiTests.ThePreviewEqualsWhatTheApprovalFreezes` |
| Prueba de correo del detalle | `SendProjectQuotationApiTests.WithoutACustomerEmailIs422` (usa `SetClientEmailAsync`) |
| Evidencia `.json` | `tests/Shared/ApiEvidence.cs`, como lo llama `PublicProjectApprovalApiTests.PublicPostAsync` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: BFF con el motivo escrito en el DTO; aislamiento de tenant (aquí por slug, sin permiso);
  validador de FluentValidation para que el 422 salga con el mapa `errors`; ningún status armado a mano (`src/Api/ApiExceptionHandler.cs`);
  «un permiso nuevo necesita dos mitades» revisado: no hay permiso ni política nuevos.
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (códigos de error que ya existen en `ProjectErrors`); el
  `Up` no borra datos (aquí no hay migración); commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición; subagente en worktree con rutas absolutas.
- `.claude/rules/quotations-pos-catalog.md`: «La vista del cliente y el PDF nunca traen tarifas, sugerido…» (por eso
  `ProjectClientTotalsDto`); «El enlace de aprobación… se cierra por la versión» y «Las rutas públicas…» (404 uniforme, 409 sin
  motivo, `no-store`, CSRF puesto, el token sólo en el cuerpo y nunca en un log); «Aprobar a mano… congela el plan de pagos»
  (`ApproveProject` reparte una sola vez; el total de una aprobada se lee de lo congelado con `FrozenTotals`); «El respaldo
  colombiano del formato regional vive en tres copias» (C no agrega una cuarta: publica lo guardado, sin respaldo propio).
- `.claude/rules/buyers-store.md`: no aplica más allá de `BuyerNoStoreMiddleware`, que ya cubre el prefijo de proyectos.
- `C:/Users/andre/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.36.0/docs/atajos.md` y `docs/evidencia.md` del plugin.

## 5. Archivos

Modificar:

- `src/Modules/Quotations/Modules.Quotations.Application/PublicProjectApproval.cs` — query y validador de la vista previa,
  `EnsureOpenAsync` y `ApplyLinkApproval` en `PublicProjectApprovals`, `ApprovePublicProjectQuotationHandler` usándolos,
  `PreviewPublicProjectQuotationHandler` nuevo, y `ComposeAsync` llenando `Regional`.
- `src/Modules/Quotations/Modules.Quotations.Application/PublicProjectQuotationDtos.cs` — `PublicProjectPreviewRequest`,
  `PublicProjectQuotationPreviewDto`, `PublicProjectRegionalFormatDto` y `Regional` en `PublicProjectQuotationDto`, con sus notas BFF.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationDtos.cs` — `CustomerEmail` en `ProjectQuotationDto` y su
  nota BFF.
- `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationComposer.cs` — lee y normaliza el correo del cliente.
- `src/Modules/Quotations/Modules.Quotations.Api/PublicProjectQuotationEndpoints.cs` — ruta `/quotation/preview` y parámetro
  `previewPolicy`.
- `src/Api/RateLimiterPolicies.cs` — constante `ProjectPublicPreview`.
- `src/Api/Program.cs` — `AddPolicy` de la vista previa y tercer argumento de `MapPublicProjectQuotationEndpoints`.
- `src/Bootstrapper/Registration/QuotationsRegistration.cs` — registro del handler de la vista previa.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` — línea
  `Modules.Quotations.Application.PreviewPublicProjectQuotationValidator | . | acceptedOptionalPhaseIds` (prueba de arquitectura
  modificada: se registra en el cierre).
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/PublicProjectApprovalApiTests.cs` — helper
  `PublicPreviewAsync` (como `PublicApproveAsync`), `SetValidUntilAsync` a `internal`, prueba de formato regional y el caso de la
  vista previa en `ThePublicRoutesNeedNoSessionAndIgnoreTheCookieWithRealAuth`.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/SendProjectQuotationApiTests.cs` — prueba del `customerEmail` del
  detalle.
- `README.md` — tabla «Rutas públicas de proyectos» (fila de `preview`, 60/min, y `regional` en el cuerpo de `lookup`) y mención de
  `customerEmail` junto al detalle.

Crear:

- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/PublicProjectQuotationPreviewApiTests.cs` — pruebas de la vista
  previa pública (`IClassFixture<SharedQuotationsHost>`, reusa los helpers `internal static` de `PublicProjectApprovalApiTests`).

## 6. Pasos

Bloque único (un implementador), cada paso con su commit. Integración filtrada por nombre de prueba mientras se itera; el gate lo
corre quien cierra la rama. Todas las pruebas usan los datos sembrados por `ProjectPricingSupport` y `SetClientEmailAsync`
(`cliente-<guid>@example.com`): nada real en la evidencia.

1. **Vista previa pública: total y no escribe (CA-1, CA-2, CA-3, CA-6).**
   - RED: en `PublicProjectQuotationPreviewApiTests`, `ThePublicPreviewIsWhatTheLinkApprovalFreezes`: con `SentToTheClientAsync`,
     `preview` con `[setup.Prototype.Mobile]` responde 200 y `totals` = (77.500.000, 1.330.000, 78.830.000); la respuesta no tiene
     ninguna clave de `ForbiddenKeys` ni el token; después la cotización sigue `Sent` con la misma versión, sin `ProjectApproval`, sin
     `Approved` en `HistoryOfAsync`, sin evento `approved.v1`, y `lookup` da `state: Open`; luego `approve` con la misma selección
     responde `quotation.totals` igual, campo a campo, a los `totals` de la vista previa. Deja
     `TestResults/evidencia/projects_public_quotation_preview.json` (la llamada a `preview`). Segunda prueba,
     `WithoutOptionalPhasesThePublicPreviewIsTheDocumentTotal`: lista vacía → (68.000.000, 1.330.000, 69.330.000) y `totalWithOptional`
     igual al de `quotation.totals` de `lookup`. RED esperado: 404 o 405 de enrutamiento (la ruta no existe).
   - GREEN: DTOs, query, validador, `EnsureOpenAsync` y `ApplyLinkApproval`, handler, ruta, política `ProjectPublicPreview` (60/min)
     y registro DI; `ApprovePublicProjectQuotationHandler` pasa a usar los dos métodos. Snapshot de `ValidationErrorKeyTests`
     actualizado. Correr también, filtradas, las de `PublicProjectApprovalApiTests` que tocan aprobar
     (`TheClientApprovesWithAndWithoutTheOptionalPhase`, `AnExpiredValidityClosesThePageBeforeTheSweep`, `AnUnknownOrRequiredPhaseIs422`,
     `TwoPublicApprovalsAtOnceLeaveOne`) para CA-9.

2. **Errores de la vista previa (CA-4).**
   - RED (si alguna pasa en verde de entrada porque el paso 1 ya puso el orden, se dice en el commit con su salida: queda como prueba
     del contrato):
     - `AnUnknownTokenPreviewIsTheSame404AsTheLookup`: token mal formado, inexistente, de otra empresa y slug desconocido → `404
       quotation.approval.not_found`, con el mismo problema (sin `traceId` ni `instance`) que `lookup` para el mismo caso.
     - `APreviewOfAClosedLinkIs409`: tras editar la cabecera (sube la versión), tras aprobar por el enlace y con `valid_until` de
       ayer (`SetValidUntilAsync`) → `409 quotation.approval.closed`; con `valid_until` de hoy → 200. Deja
       `TestResults/evidencia/projects_public_quotation_preview_closed.json` (el caso vencido).
     - `AnInvalidPhaseListInThePreviewIs422`: fase obligatoria, de otra cotización, id vacío, repetida y lista que falta → `422
       validation.failed` con `errors` de una sola clave, `acceptedOptionalPhaseIds`. Deja
       `TestResults/evidencia/projects_public_quotation_preview_phase_invalid.json` (la fase obligatoria).
     - `AnExpiredPreviewWithABadListIs409NotA422`: vigencia vencida y lista con id vacío → 409 (el estado va antes que el campo).
   - GREEN: si alguna falla, el orden de `PreviewPublicProjectQuotationHandler` (404 → 409 → validador → fases) es lo que se corrige.

3. **Sesión, CSRF, `no-store` y limitador (CA-5).**
   - RED: `ThePreviewLimiterAnswers429PerIp` en `PublicProjectQuotationPreviewApiTests`: 60 llamadas con slug inexistente dan 404,
     la 61 da `429` con `Retry-After` y `no-store`, otra IP sigue en 404; además las 404 y 409 de los pasos anteriores afirman
     `no-store`. En `PublicProjectApprovalApiTests.ThePublicRoutesNeedNoSessionAndIgnoreTheCookieWithRealAuth` se suma el caso de
     `preview`: con autenticación real y `X-Qep-Client` da 200; sin `X-Qep-Client`, 403 que nombra `X-Qep-Client`.
   - GREEN: ya debería pasar con el paso 1 (la política y el grupo); si no, se corrige la política o el `Map`.

4. **Correo del cliente en el detalle (CA-7).**
   - RED: `TheDetailCarriesTheCustomerEmailOrNull` en `SendProjectQuotationApiTests`: con `SetClientEmailAsync(setup)` el detalle trae
     `customerEmail` igual al correo escrito; con `withEmail: false`, `null` (la clave presente); con `UPDATE customers.customers SET
     email = '   '`, `null`; lo lee también el estimador (`setup.Estimator`), que no tiene `pricing`. Deja
     `TestResults/evidencia/projects_quotation_detail_customer_email.json` (el `GET` del gestor con correo). RED esperado: error de
     compilación si la prueba lee `ProjectQuotationDto.CustomerEmail` tipado (sin contenedores, evidencia la salida del build).
   - GREEN: `CustomerEmail` en el DTO y la lectura en `ProjectQuotationComposer`.

5. **Formato regional en la página pública (CA-8).**
   - RED: `TheLookupCarriesTheTenantRegionalFormat` en `PublicProjectApprovalApiTests`: con
     `SetTenantRegionalFormatAsync(factory, tenantId, TenantDateFormats.MonthDayYear, TenantNumberFormats.DotDecimal)`, `lookup` trae
     `regional` = (`timeZone` del tenant sembrado, `MM/dd/yyyy`, `1,234.56`) y no trae `defaultCurrency`; `approve` trae el mismo
     `regional`. Deja `TestResults/evidencia/projects_public_quotation_lookup_regional_format.json`.
   - GREEN: `PublicProjectRegionalFormatDto`, `Regional` en `PublicProjectQuotationDto` y `ComposeAsync` lo llena.

6. **Documentación del contrato.** `README.md` (tabla de rutas públicas, `regional`, `customerEmail`). Commit `docs:` aparte.
   `docs/estado.md` y el registro no se tocan en la rama: van en `develop` al mergear.

Evidencia esperada en `TestResults/evidencia/` (la escriben las pruebas con `ApiEvidence.WriteAsync`, nunca a mano):
`projects_public_quotation_preview.json`, `projects_public_quotation_preview_closed.json`,
`projects_public_quotation_preview_phase_invalid.json`, `projects_quotation_detail_customer_email.json` y
`projects_public_quotation_lookup_regional_format.json`.

## 7. Atajos prohibidos

- Copiar en el handler nuevo la secuencia de `ApprovePublicProjectQuotationHandler` en vez de extraer `EnsureOpenAsync` /
  `ApplyLinkApproval`.
- Calcular el total de la vista previa con una fórmula propia (sumar el precio de la fase al total, repartir IVA a mano) en vez de
  aprobar en memoria y leer `ProjectClientView.Build(...).Totals`.
- Leer la cotización rastreada en la vista previa, o llamar `SaveChangesAsync` en ella.
- Devolver `ProjectPricingTotalsDto` o `ProjectPlanPricingDto` a la página pública (saca `suggested` o tarifas).
- Reusar la política de `lookup` o quitar el limitador; armar un 404, 409 o 422 a mano en el handler o en el endpoint.
- Validar el token con FluentValidation (un token mal formado es el 404 uniforme, no un 422).
- Cambiar el orden de errores de `approve` al refactorizar (el validador antes de la vigencia).
- Un `ValidationException` sin el validador (un 422 sin el mapa `errors` que la página sabe leer).
- Poner el token en la ruta, en un log, en la auditoría o en la respuesta.
- Hacer `CustomerEmail` no anulable o devolver `""` en vez de `null`; quitarle el default (rompe a quien construye el DTO).
- Añadir un respaldo colombiano propio para `regional` (sería la cuarta copia del respaldo).
- Pruebas que simulan `PublicProjectApprovals`, `ProjectClientView` u otra clase propia, o que comparan los totales contra un valor
  calculado igual que el código (los esperados son los literales del prototipo y la respuesta de `approve`).
- Evidencia tomada a mano (un `curl`, una captura, un `.json` escrito por el agente).
- Datos reales en un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- Los nombres exactos de las pruebas y de los helpers de prueba, si conservan lo que afirman.
- Dividir `PublicProjectQuotationPreviewApiTests` en más de una clase o dejar algún caso en `PublicProjectApprovalApiTests`.
- La redacción de las notas BFF y de los mensajes, en tuteo.
- Si `ApplyLinkApproval` devuelve `DateTimeOffset` o nada (y el handler toma `calendar.UtcNow`), mientras ambos handlers usen el mismo
  método.
- El orden de los commits dentro del bloque, siempre con la prueba RED antes del cambio.
