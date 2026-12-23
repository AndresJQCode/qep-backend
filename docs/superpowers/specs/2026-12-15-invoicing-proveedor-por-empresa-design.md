# Facturación electrónica: módulo común y proveedor por empresa (rebanada 1 de 7)

- Fecha: 2026-12-15
- Tarjeta: <https://trello.com/c/6NJXVrOw> — «500 - [backend] Facturación electrónica: módulo común y proveedor por empresa»
- Rama: `feature/invoicing-provider-per-company`
- Estado: plan cerrado (los specs no piden aprobación, decisión del owner del 2026-12-06)

## 1. Qué y por qué

Copia literal del pedido (tarjeta):

> Crear el módulo `Invoicing` con la asignación de proveedor de facturación por empresa, para que la elección deje de vivir
> dentro de Siigo. Rebanada 1 de 7.

Prototipo: https://claude.ai/artifact/HU3wRGeDbtNrDJuCZhvn8X, mesas `Main`, `2v-despues-sin-conexiones`, `3-despues-elegir`, `1-despues-asistente`.

Necesidad: https://trello.com/c/5uc6XOmg

Evidencia: API

Hoy la **Empresa** que factura con una conexión de Siigo vive en `siigo.settings.company_id` (único por tenant,
`IX_settings_tenant_company`). Esta rebanada saca esa elección a un módulo propio, **Facturación electrónica** (`Invoicing`), que
guarda por empresa qué **Proveedor de facturación** (`InvoicingProvider`) y qué conexión usa. Siigo pasa a ser un proveedor que
se enchufa por un puerto; la pantalla nueva (`Main`: Empresa, Proveedor de facturación, Conexión, Estado «Lista para facturar» /
«Faltan N pasos» / «No factura») lee `GET /invoicing/companies`.

Contrato aprobado por el owner (2026-12-15), bajo `/api/v1/tenants/{tenantId}`:

- `GET /invoicing/companies` (`invoicing.settings.manage`) → `{ hasConnections, companies: [{ companyId, name, taxId, version,
  provider: { key, name } | null, connection: { id, name } | null, status: "Ready" | "Incomplete" | "NotInvoicing",
  missingSteps }] }`. `provider` y `connection` nulos = no factura; `version` 0 = sin asignación guardada.
- `GET /invoicing/companies/{companyId}/options` → `{ providers: [{ key, name, connections: [{ id, name }] }] }`: sólo las
  conexiones que no facturan para otra empresa, más la propia.
- `PUT /invoicing/companies/{companyId}/provider`, `If-Match` con `version`, cuerpo `{ connectionId: guid | null }` (nulo = «Sin
  proveedor»). Responde la fila. Errores: 409 `invoicing.assignment.open_invoices` con `openInvoices: [{ orderId, orderNumber,
  status }]`; 409 `invoicing.assignment.connection_taken`; 422 `invoicing.assignment.connection_invalid` (campo `connectionId`).
- `PUT /siigo/connections/{connectionId}/company` (ya existe) sigue viva para el frontend viejo, con sus códigos de hoy, y escribe
  en la misma asignación.
- Módulo `invoicing`, depende de `orders`, fuera de los predeterminados; todo tenant con `siigo` lo recibe en la migración.
- Permisos `invoicing.settings.manage`, `invoicing.invoice.issue`, `invoicing.calls.read`. Cada rol que tenga el equivalente de
  Siigo lo recibe; de fábrica, `admin` y `billing`. Hasta la rebanada 7, toda ruta `/siigo…` acepta el permiso viejo o su
  equivalente nuevo, y el módulo `siigo` o `invoicing`.

Criterios de aceptación (de la tarjeta, numerados para este spec):

- **CA-1.** Tras migrar, cada empresa con Siigo aparece asignada a su conexión, y ningún usuario pierde acceso con el frontend
  viejo ni con el nuevo.
- **CA-2.** Un rol que sólo tiene los permisos nuevos puede usar las rutas `/siigo…` equivalentes.
- **CA-3.** Una conexión no puede quedar en dos empresas, tampoco con dos peticiones a la vez.
- **CA-4.** Con una factura en envío o por confirmar, cambiar o quitar el proveedor responde 409
  `invoicing.assignment.open_invoices` con la lista, y no cambia nada.
- **CA-5.** Asignar por la ruta vieja o por la nueva deja el mismo resultado, y Siigo emite con la asignación vigente.
- **CA-6.** Una prueba de arquitectura impide que `Invoicing` y `Siigo` se referencien.

Fuera de esta rebanada (tarjeta): mover facturas y tandas (2); diálogo de cambio y reglas de la conexión (5); retirar lo viejo
(7). Decisiones pendientes del owner: ninguna.

## 2. Diseño

### Glosario

| Término | Nombre en código | Dónde |
| --- | --- | --- |
| Facturación electrónica | `Invoicing` (módulo, esquema `invoicing`, clave de módulo `invoicing`) | `src/Modules/Invoicing/` |
| Proveedor de facturación | `IInvoicingProvider` (puerto), `ProviderKey` en la fila | `Modules.Invoicing.Application` |
| Empresa | `CompanyId` (sin FK, referencia blanda) | `invoicing.company_providers.company_id` |
| Asignación (empresa → proveedor y conexión) | `CompanyInvoicingProvider` | `Modules.Invoicing.Domain` |

Al glosario (`docs/glosario.md`) entran **Facturación electrónica** y **Proveedor de facturación**, con las definiciones de la
tarjeta y «_Evitar:_ proveedor, a secas».

### Piezas por capa

**Modules.Invoicing.Domain** (sólo `BuildingBlocks.Domain`)

- `CompanyInvoicingProvider`: `TenantId`, `CompanyId` (PK compuesta `(tenant_id, company_id)`), `ProviderKey?`, `ConnectionId?`,
  `Version` (`long`, token de concurrencia), `CreatedAt`, `UpdatedAt`. `static Create(Guid tenantId, Guid companyId,
  DateTimeOffset now)`; `Assign(string providerKey, Guid connectionId, DateTimeOffset now)`; `Clear(DateTimeOffset now)` (deja
  `ProviderKey` y `ConnectionId` en `null`, la fila sigue para que `version` proteja el siguiente `If-Match`); `bool Invoices`.
  `Assign` y `Clear` suben `Version` (como `SiigoSettings.Touch`). Los dos campos van juntos: o los dos o ninguno.
- `InvoicingStatus` (`Ready`, `Incomplete`, `NotInvoicing`) y `InvoicingStatusRule.Of(bool invoices, IReadOnlyList<string>
  missingSteps)`: sin proveedor → `NotInvoicing`; con pasos faltantes → `Incomplete`; si no → `Ready`.
- `InvoicingErrorCodes`: `AssignmentOpenInvoices = "invoicing.assignment.open_invoices"`, `AssignmentConnectionTaken =
  "invoicing.assignment.connection_taken"`, `AssignmentConnectionInvalid = "invoicing.assignment.connection_invalid"`,
  `AssignmentCompanyInvalid = "invoicing.assignment.company_invalid"` (este último no está en el contrato: ver §8, decisión D-3).
- `InvoicingDomainException : DomainException, IHasFieldErrors` (422 con campo), calco de `StoreDomainException`.

**Modules.Invoicing.Application** (referencia `Invoicing.Domain`, `Tenancy.Application`, `Tenancy.Domain`,
`BuildingBlocks.*`; ningún otro módulo de negocio)

- `InvoicingPermissions`: `SettingsManage = "invoicing.settings.manage"`, `InvoiceIssue = "invoicing.invoice.issue"`,
  `CallsRead = "invoicing.calls.read"`.
- `InvoicingAuthorization.EnsureAsync(ICurrentUser, ITenantModules, Guid tenantId, string permission, CancellationToken)`:
  tenant de la ruta, permiso y módulo `invoicing` (`TenantModuleGuard.EnsureEnabledAsync`), calco de `SiigoAuthorization`. 403
  antes de tocar el repositorio.
- Puertos (`InvoicingPorts.cs`):
  - `IInvoicingProvider`: `string Key`, `string Name`,
    `Task<IReadOnlyList<InvoicingConnectionRef>> ListConnectionsAsync(Guid tenantId, CancellationToken)`,
    `Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> MissingStepsAsync(Guid tenantId, IReadOnlyCollection<Guid>
    connectionIds, CancellationToken)`,
    `Task<IReadOnlyList<InvoicingOpenInvoice>> ListOpenInvoicesAsync(Guid tenantId, Guid connectionId, CancellationToken)`,
    `Task ApplyAssignmentAsync(InvoicingAssignmentChange change, CancellationToken)` (corre **dentro** de la transacción de
    Invoicing; ver «Espejo»). Se registran varias implementaciones (`IEnumerable<IInvoicingProvider>`); hoy sólo la de Siigo.
    **Invoicing nunca pregunta por «siigo»**: nombres, conexiones, pasos y facturas abiertas llegan por aquí.
  - `InvoicingConnectionRef(Guid Id, string Name)`, `InvoicingOpenInvoice(Guid OrderId, string? OrderNumber, string Status)`
    (`Status`: `"Sending"` | `"ToConfirm"`), `InvoicingAssignmentChange(Guid TenantId, Guid CompanyId, Guid?
    ReleasedConnectionId, Guid? AssignedConnectionId)`.
  - `IInvoicingCompanyDirectory`: `ListAsync(Guid tenantId, CancellationToken)` y `FindAsync(Guid tenantId, Guid companyId,
    CancellationToken)` → `InvoicingCompanyRef(Guid Id, string Name, string TaxId, bool IsActive)`.
  - `ICompanyInvoicingProviderRepository`: `ListAsync(tenantId)`, `FindAsync(tenantId, companyId)`,
    `FindByConnectionAsync(tenantId, connectionId)`, `Add`. Todo método recibe `tenantId`.
  - `IInvoicingUnitOfWork`: `SaveChangesAsync`, `BeginTransactionAsync` (calco de `SuppliersUnitOfWork`).
  - `IInvoicingAuditPublisher` (acción `invoicing.assignment.changed`, recurso `company`).
- Casos de uso (`InvoicingCompanies.cs`):
  - `ListInvoicingCompaniesQuery(Guid TenantId)` → `InvoicingCompaniesDto(bool HasConnections, IReadOnlyList<InvoicingCompanyDto>
    Companies)`.
  - `GetInvoicingOptionsQuery(Guid TenantId, Guid CompanyId)` → `InvoicingOptionsDto(IReadOnlyList<InvoicingProviderOptionDto>
    Providers)`; `InvoicingProviderOptionDto(string Key, string Name, IReadOnlyList<InvoicingConnectionDto> Connections)`.
  - `AssignInvoicingProviderCommand(Guid TenantId, Guid CompanyId, Guid? ConnectionId, long ExpectedVersion)` →
    `InvoicingCompanyDto`, con `AssignInvoicingProviderValidator` (`CompanyId` no vacío, `ExpectedVersion >= 0`).
  - `InvoicingCompanyDto(Guid CompanyId, string Name, string TaxId, long Version, InvoicingProviderRefDto? Provider,
    InvoicingConnectionDto? Connection, string Status, IReadOnlyList<string> MissingSteps)`. Nota BFF en el DTO: `status` y
    `missingSteps` se calculan aquí porque la pantalla no conoce los pasos de cada proveedor; `missingSteps` viaja siempre (vacío
    si no factura); los enums viajan con su nombre.
- `InvoicingAssignments` (servicio de aplicación público, para el adaptador de la ruta vieja y la emisión de Siigo):
  - `Task<Guid?> FindConnectionAsync(Guid tenantId, Guid companyId, string providerKey, CancellationToken)`.
  - `Task<InvoicingMoveOutcome> MoveConnectionAsync(Guid tenantId, string providerKey, Guid connectionId, Guid companyId,
    CancellationToken)`: la semántica de la ruta vieja (ver «Ruta vieja»). `InvoicingMoveOutcome`: `Assigned`, `CompanyTaken`.
  - Comparte con el handler del `PUT` un núcleo `AssignmentWriter.ApplyAsync(...)` (transacción, verificación de facturas
    abiertas, guardado, espejo, auditoría): una sola regla para los dos caminos (CA-5).
- `InvoicingOpenInvoicesException : ResourceConflictException, IHasProblemExtensions` (409 `invoicing.assignment.open_invoices`,
  extensión `openInvoices`), calco de `HandlingUnitHasOpenTaskException`. Mensaje: «Esta empresa tiene facturas en envío o por
  confirmar. Resuélvelas antes de cambiar el proveedor de facturación.»
- `ResourceConflictException("invoicing.assignment.connection_taken", "Esa conexión ya factura para otra empresa.")`.
- `InvoicingDomainException(AssignmentConnectionInvalid, "Elige una conexión de un proveedor de facturación.", errors
  ["ConnectionId"])` y `(AssignmentCompanyInvalid, "Esta empresa no está activa.", errors["CompanyId"])`.

**Modules.Invoicing.Infrastructure**

- `InvoicingDbContext` (esquema `invoicing`, historial en `invoicing`), con `AuditDbContext.ConfigureEntry(..., ownsTable: false)`.
  Tabla `invoicing.company_providers`: `tenant_id`, `company_id` (PK `PK_company_providers`), `provider_key` (`varchar(40)`
  nulo), `connection_id` (nulo), `version` `bigint` concurrency token, `created_at`, `updated_at`; `CHECK
  CK_company_providers_pair` (`(provider_key IS NULL) = (connection_id IS NULL)`); índice único
  `IX_company_providers_tenant_connection (tenant_id, connection_id)` (los `NULL` no chocan en PostgreSQL).
- `InvoicingDbContextFactory`, `InvoicingDatabaseInitializer`, `InvoicingInfrastructureExtensions` (calco de Loans).
- `CompanyInvoicingProviderRepository`.
- `InvoicingUnitOfWork`: `ReferenceSource CompanyReference = new(typeof(CompanyInvoicingProvider),
  nameof(CompanyInvoicingProvider.CompanyId), InvoicingErrorCodes.AssignmentCompanyInvalid)` y `SaveChangesAsync` por
  `CompanyReferenceLock.Protocol.SaveHoldingAsync` (calco de `SiigoUnitOfWork`). Traduce, por nombre de índice:
  `DbUpdateConcurrencyException` → 412 `concurrency.conflict`; `23505` en `IX_company_providers_tenant_connection` → 409
  `connection_taken`; `23505` en `PK_company_providers` (dos primeras asignaciones a la vez con `If-Match: 0`) → 412.
- `InvoicingAuditPublisher` (`Source = "invoicing"`), `InvoicingTenantDataPurger` (`Stage = Default`, tabla
  `invoicing.company_providers`).
- Migración `InitialInvoicing` (ver «Migraciones»).

**Modules.Invoicing.Api**: `InvoicingEndpoints.MapInvoicingEndpoints`, grupo `/api/v1/tenants/{tenantId:guid}/invoicing`,
`RequireAuthorization(InvoicingPermissions.SettingsManage)`; `GET /companies`, `GET /companies/{companyId:guid}/options`,
`PUT /companies/{companyId:guid}/provider` (`If-Match` obligatorio: sin él, 428 como `RequireVersion` de `SiigoEndpoints`;
responde `ETag` con la versión nueva).

**Modules.Siigo** (cambios)

- `SiigoPermissions`: tres constantes nuevas con el equivalente literal (`SettingsManageEquivalent =
  "invoicing.settings.manage"`, `InvoiceIssueEquivalent`, `CallsReadEquivalent`), porque Siigo no ve Invoicing; las amarra a
  `InvoicingPermissions` una prueba en `CompositionRootTests`.
- `SiigoAuthorization.EnsureAsync`: acepta el permiso o su equivalente, y `TenantModuleGuard.EnsureAnyEnabledAsync` con
  `[Siigo, Invoicing]`.
- `SiigoSettings.ReleaseCompany()` (deja `CompanyId` en `null`, sube `Version`).
- Puerto nuevo `ISiigoCompanyAssignments` (en `SiigoPorts.cs`): `FindConnectionOfCompanyAsync(Guid tenantId, Guid companyId,
  CancellationToken)` y `AssignAsync(Guid tenantId, Guid connectionId, Guid companyId, CancellationToken)` →
  `SiigoCompanyAssignmentOutcome` (`Assigned`, `CompanyTaken`).
- Servicios públicos nuevos en `Modules.Siigo.Application/Invoicing/` para el adaptador del proveedor:
  - `SiigoInvoicingFacts`: `ListConnectionsAsync`, `MissingStepsAsync` (pasos de `SiigoSettingsReadiness` incompletos con el
    paso `Credentials` de `SiigoSettingsSupport.CredentialsStep`, **sin** `Company` —lo pone Invoicing— ni `Products`, que
    nunca falta; nombres del enum: `"Credentials"`, `"Document"`, `"Taxes"`, `"Payments"`, `"Sellers"`) y
    `ListOpenInvoicesAsync` (facturas `IsOpen`: `Pending` → `"Sending"`, `Unknown` → `"ToConfirm"`; número de pedido por
    `ISiigoOrderSource.ListLabelsAsync`).
  - `SiigoCompanyMirror.ApplyAsync(Guid tenantId, Guid companyId, Guid? releasedConnectionId, Guid? assignedConnectionId,
    CancellationToken)`: suelta primero (`ReleaseCompany`, guarda) y después asigna (`FindOrCreate` + `AssignCompany`, guarda),
    por el índice único `IX_settings_tenant_company`; deja la auditoría de Siigo de hoy (`siigo.settings.company_assigned`).
- `ISiigoSettingsRepository.FindByConnectionForInvoiceAsync(Guid tenantId, Guid connectionId, IReadOnlyCollection<Guid>
  variantIds, CancellationToken)` (mismas inclusiones que `FindByCompanyAsync`) y
  `ISiigoInvoiceRepository.ListOpenByConnectionAsync(Guid tenantId, Guid connectionId, CancellationToken)`.
- `SiigoInvoiceSupport.LoadAsync`: la conexión sale de `ISiigoCompanyAssignments.FindConnectionOfCompanyAsync` (sin
  asignación → el mismo 422 `siigo.invoice.no_connection` de hoy) y la configuración de `FindByConnectionForInvoiceAsync`.
- `AssignSiigoCompanyHandler`: conserva autorización, validador, conexión (403), `EnsureVersion` (412) y empresa activa (422
  `siigo.settings.company_invalid`); el borrado del «holder» viejo y la escritura pasan a `ISiigoCompanyAssignments.AssignAsync`;
  `CompanyTaken` → 409 `siigo.settings.company_taken`. Después relee la configuración (la escribió otro contexto) y responde el
  DTO de hoy.

**Bootstrapper**

- `Registration/InvoicingRegistration.cs`: `AddInvoicingModule` (handlers, validador, `InvoicingAssignments` a mano),
  `AddInvoicingModuleAdapters` (`IInvoicingCompanyDirectory` → `InvoicingCompanyDirectory`; `IInvoicingProvider` →
  `SiigoInvoicingProvider`), `AddInvoicingModulePermissions` (tres `PermissionDefinition`, categoría «Facturación electrónica»,
  `RequiredModules: [ModuleKeys.Invoicing]`, riesgo `high` como sus pares de Siigo) y `AddInvoicingModulePolicies` (una por
  permiso, `AddPermissionRequirement`).
- `SiigoRegistration.AddSiigoModulePolicies`: cada política pasa a `AddAnyPermissionRequirement(policy, SiigoPermissions.X,
  InvoicingPermissions.Y)`; el nombre de la política no cambia, así que `SiigoEndpoints` no se toca y
  `PermissionPolicyCoverageTests` sigue en verde. `AddSiigoModuleAdapters` suma `ISiigoCompanyAssignments` →
  `SiigoCompanyAssignments`.
- `AuthorizationRegistration`: los tres permisos en la lista de `admin` y en la plantilla `billing`; llamadas a
  `AddInvoicingModulePermissions()` y `.AddInvoicingModulePolicies()`.
- `SiigoInvoicingProvider : IInvoicingProvider` (`Key = IntegrationProviders.Siigo.Key`, `Name` = nombre visible del proveedor
  en `IntegrationProviders`): delega en `SiigoConnectionDirectory.ListByTenantAsync` y `SiigoInvoicingFacts`.
  `ApplyAssignmentAsync` crea un **scope hijo** (`IServiceScopeFactory.CreateAsyncScope`), enrola su `SiigoDbContext` en la
  conexión y la transacción del `InvoicingDbContext` del request (`SetDbConnection(..., contextOwnsConnection: false)` +
  `UseTransactionAsync`, como `SiigoCredentialChangeGuard`) y llama `SiigoCompanyMirror.ApplyAsync`. Scope hijo porque el
  `SiigoDbContext` del request sigue en uso después (DTO, ruta vieja) y no puede quedar apuntando a una transacción terminada
  (la advertencia de `SiigoCredentialChangeGuard`). Sólo actúa sobre las conexiones que son suyas (consulta su lista).
- `SiigoCompanyAssignments : ISiigoCompanyAssignments`: reenvía a `InvoicingAssignments` con `providerKey = "siigo"`.
- `InvoicingCompanyDirectory : IInvoicingCompanyDirectory` sobre `ICompanyRepository` (`SearchAsync` sin filtros y `FindAsync`).
- `SiigoBatchItemInvoker`: acepta `siigo.invoice.issue` o `invoicing.invoice.issue`.
- `CompanyUsageChecker.UsageSql`: suma `invoicing.company_providers WHERE tenant_id = @tenant_id AND company_id = @company_id AND
  connection_id IS NOT NULL` (una fila «Sin proveedor» no frena el borrado de la empresa).

**Tenancy**: `TenantModuleKeys.Invoicing = Define("invoicing")`, al final de `All`, `Dependencies[Invoicing] = [Orders]`, fuera de
`DefaultForNewTenants`; migración `AddInvoicingModuleKey`.

**Authorization**: `PermissionVocabulary.CategoryLabels["Facturación electrónica"]`; migración `GrantInvoicingPermissions`.

**Api**: `Api.csproj` referencia `Modules.Invoicing.Api` e `Infrastructure`; `Program.cs` mapea `MapInvoicingEndpoints()` e
inicializa la base de Invoicing dentro de `RunUnderStartupLockAsync`, **después de Siigo** (la migración lee
`siigo.settings`) y de Audit.

### Flujo del `PUT /invoicing/companies/{companyId}/provider`

1. `InvoicingAuthorization.EnsureAsync(..., SettingsManage)`; validador.
2. Empresa por `IInvoicingCompanyDirectory.FindAsync`; no existe en el tenant → 403 `authorization.denied` (no confirma ids de
   otro tenant, como la conexión ajena en Siigo).
3. Fila actual (`FindAsync`); `EnsureVersion(fila?.Version ?? 0, expected)` → 412.
4. Con `connectionId`: el proveedor dueño de la conexión es el que la lista en `ListConnectionsAsync`; ninguno → 422
   `connection_invalid` (campo `connectionId`). Empresa inactiva → 422 `company_invalid`.
5. Igual a la vigente → responde la fila sin escribir ni auditar.
6. `FindByConnectionAsync` de otra empresa → 409 `connection_taken`.
7. Conexión que se suelta (la vigente, al cambiar o quitar): `ListOpenInvoicesAsync` del proveedor; con alguna → 409
   `open_invoices` con la lista, **antes** de abrir la transacción: nada cambia (CA-4).
8. Transacción: `Assign`/`Clear`, `SaveChangesAsync` (candado compartido de la empresa, índice único), `ApplyAssignmentAsync` del
   proveedor que suelta y del que recibe, auditoría, commit.
9. Responde la fila con `status` y `missingSteps` recalculados.

### Ruta vieja (`PUT /siigo/connections/{connectionId}/company`)

`InvoicingAssignments.MoveConnectionAsync(tenant, "siigo", A, Y)` conserva la semántica de hoy: si `Y` ya factura con otra
conexión que **existe** → `CompanyTaken` (409 `siigo.settings.company_taken`); una conexión borrada se suelta, como hoy. Si `A`
facturaba para `X` (≠ `Y`), `X` queda «Sin proveedor» (`Clear`) y `Y` recibe `A`, en la misma transacción. Las facturas abiertas
de `A` frenan igual que en la ruta nueva (409 `invoicing.assignment.open_invoices`, ver «Desviaciones»). Una carrera que el
índice detecta en esta ruta sale como 412 `concurrency.conflict` (la pantalla vieja relee y reintenta).

### Espejo en `siigo.settings.company_id`

La columna se conserva y se escribe en la **misma transacción** que `invoicing.company_providers`, por
`IInvoicingProvider.ApplyAssignmentAsync`. Motivos: la configuración de Siigo (cuentas de cobro, retenciones, paso «Empresa»,
`UpdateSiigoTaxes`) sigue leyéndola hasta la rebanada 7; un rollback a la imagen anterior encuentra el dato al día; y el índice
`IX_settings_tenant_company` sigue siendo una segunda barrera. La fuente de verdad para emitir es Invoicing
(`SiigoInvoiceSupport.LoadAsync` lee por el puerto).

### Migraciones (todas con `Up` aditivo)

| Módulo | Migración | `Up` | `Down` |
| --- | --- | --- | --- |
| Tenancy | `AddInvoicingModuleKey` | Rehace `CK_tenant_modules_module_key` con `invoicing` al final (calco de `AddCoordinadoraModuleKey`). `INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source, status, status_changed_at, hidden_in_menu) SELECT tenant_id, 'invoicing', now(), 'backfill', status, now(), hidden_in_menu FROM tenancy.tenant_modules WHERE module_key = 'siigo' ON CONFLICT DO NOTHING`. | Rehace el `CHECK` sin `invoicing` sólo si no hay filas; borra las filas `invoicing` (el `Down` puede `DELETE`). |
| Authorization | `GrantInvoicingPermissions` | Por cada par: `UPDATE "authorization".roles SET permissions = array_append(permissions, 'invoicing.x') WHERE 'siigo.x' = ANY(permissions) AND NOT ('invoicing.x' = ANY(permissions))`. Sólo agrega un elemento; no pisa ni quita ninguno. | `array_remove` de los tres. |
| Invoicing | `InitialInvoicing` | `EnsureSchema`, `CreateTable company_providers`, índices y `CHECK`. Después, con `DO $$ ... IF to_regclass('siigo.settings') IS NOT NULL`: `INSERT INTO invoicing.company_providers (tenant_id, company_id, provider_key, connection_id, version, created_at, updated_at) SELECT s.tenant_id, s.company_id, 'siigo', s.connection_id, 1, now(), now() FROM siigo.settings s WHERE s.company_id IS NOT NULL AND EXISTS (SELECT 1 FROM integrations.connections c WHERE c.id = s.connection_id AND c.tenant_id = s.tenant_id) ON CONFLICT DO NOTHING`. | `DropTable`. |

Ningún `Up` tiene `DELETE`, `TRUNCATE`, `DROP` de tabla o columna ni un `UPDATE` que pise un valor: el de Authorization agrega un
código a una lista y no se pierde nada. Antes del merge se revisan los tres `Up` y se le informa el resultado al owner (regla dura).

**Despliegue con corte, no aditivo para los pods viejos.** `TenantModuleKey.Parse` lanza con una clave desconocida: un pod viejo
que lea la fila `invoicing` de `tenant_modules` falla. Va con `Recreate` o el backend a cero réplicas
(`.claude/rules/build-y-despliegue.md`). Lo demás sí es aditivo.

### Puntos sensibles

- **Permisos:** dos mitades por permiso nuevo (constante en `InvoicingPermissions` + política en `AddInvoicingModulePolicies` de
  `src/Bootstrapper/Registration/InvoicingRegistration.cs`); las tres políticas de Siigo pasan a «cualquiera de los dos».
- **Aislamiento de tenant:** ruta con `{tenantId:guid}` + política + `InvoicingAuthorization` en cada handler; 403, nunca 404
  (empresa de otro tenant incluida). Todo método de repositorio recibe `tenantId`.
- **Contratos HTTP:** tres rutas nuevas; la vieja conserva forma y códigos, con la desviación de abajo.
- **Migraciones:** tres, con corte por la clave de módulo; la de Invoicing lee `siigo.settings` e `integrations.connections` por
  nombre (entrada en `.claude/rules/sql-entre-modulos.md`).
- **Empresa sin FK:** `CompanyUsageChecker` (+ sus pruebas) y `CompanyReferenceLock` por `InvoicingUnitOfWork`.
- **Eliminar el espacio de trabajo:** `InvoicingTenantDataPurger`.
- **Caché de permisos:** la migración cambia roles por SQL; los pods arrancan de cero con el corte, y Valkey sirve lo viejo ≤ 60 s
  (`.claude/rules/infra-valkey-sesiones.md`). Aceptado.

### Desviaciones del contrato

- **La ruta vieja puede responder 409 `invoicing.assignment.open_invoices`.** Hoy no frena por facturas abiertas. Sin esto, la
  ruta vieja dejaría cambiar lo que la nueva no deja y se rompería CA-5 («el mismo resultado»). Es un código nuevo en esa ruta.
- **422 `invoicing.assignment.company_invalid`** (campo `companyId`) en la ruta nueva: el contrato no lo nombra, pero el candado
  de referencias exige un código para «la empresa ya no está» y la regla de Siigo de hoy no deja asignar una empresa inactiva.

### Alternativas descartadas

- **Camino corto: dejar la asignación en `siigo.settings` y que `/invoicing` la lea por SQL.** La tarjeta pide que la elección
  deje de vivir en Siigo; el siguiente proveedor no tendría dónde guardarse.
- **Camino corto: `Invoicing` referencia `Modules.Siigo.Application`.** Prohibido por la arquitectura aprobada y por CA-6; la unión
  va en Bootstrapper.
- **Borrar `siigo.settings.company_id` y leer todo por el puerto.** Es la rebanada 7 (contract); hoy rompería el rollback y cinco
  lectores de Siigo.
- **Borrar la fila al quitar el proveedor.** `version` volvería a 0 y un `If-Match: 0` viejo pasaría; la fila con nulos conserva
  la concurrencia.
- **Políticas nuevas `SiigoPolicies` con otro nombre.** Habría que tocar cada `RequireAuthorization` de `SiigoEndpoints`;
  cambiar el requisito de la política existente basta y `PermissionPolicyCoverageTests` lo admite.
- **Enrolar el `SiigoDbContext` del mismo scope** (como `SiigoCredentialChangeGuard`): aquí el contexto del request se vuelve a
  usar después del commit; el scope hijo lo evita.
- **SQL crudo en Bootstrapper para facturas abiertas** (como `SiigoOpenInvoiceCheck`): Siigo ya tiene el repositorio tipado y
  el estado `IsOpen`; un servicio de Siigo evita acoplar columnas por nombre.

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| `.csproj` de las cuatro capas | `src/Modules/Loans/Modules.Loans.{Domain,Application,Infrastructure,Api}/*.csproj` |
| `InvoicingLayerTests.cs` | `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs` y `SiigoLayerTests.cs` |
| `InvoicingAuthorization` | `src/Modules/Siigo/Modules.Siigo.Application/SiigoAuthorization.cs` |
| `CompanyInvoicingProvider` (versión, `Touch`) | `src/Modules/Siigo/Modules.Siigo.Domain/SiigoSettings.cs` |
| `InvoicingDomainException` con campo | `src/Modules/Store/Modules.Store.Domain/StoreDomainException.cs` |
| `InvoicingOpenInvoicesException` | `src/Modules/Wms/Modules.Wms.Application/Tasks/HandlingUnitHasOpenTaskException.cs` |
| Handler de asignación (`EnsureVersion`, auditoría) | `src/Modules/Siigo/Modules.Siigo.Application/Settings/AssignSiigoCompany.cs` y `SiigoSettingsSupport.cs` |
| `InvoicingUnitOfWork` (candado de empresa, traducción por índice) | `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoUnitOfWork.cs` |
| `BeginTransactionAsync` | `src/Modules/Suppliers/Modules.Suppliers.Infrastructure/Persistence/SuppliersUnitOfWork.cs` |
| `InvoicingDbContext`, factory, inicializador, extensiones | `LoansDbContext.cs`, `LoansDbContextFactory.cs`, `LoansDatabaseInitializer.cs`, `LoansInfrastructureExtensions.cs` |
| `InvoicingAuditPublisher`, `InvoicingTenantDataPurger` | `LoansAuditPublisher.cs`, `src/Modules/Coordinadora/Modules.Coordinadora.Infrastructure/Persistence/CoordinadoraTenantDataPurger.cs` |
| `InvoicingEndpoints` (`If-Match`, `ETag`) | `src/Modules/Siigo/Modules.Siigo.Api/SiigoEndpoints.cs` (`RequireVersion`, `AssignCompanyAsync`) |
| `InvoicingRegistration.cs` | `src/Bootstrapper/Registration/CoordinadoraRegistration.cs` y `SiigoRegistration.cs` |
| Política «cualquiera de» | `AddAnyPermissionRequirement` en `src/Bootstrapper/Registration/AuthorizationRegistration.cs` (uso: `PayrollPolicies.SettingsView`) |
| `SiigoInvoicingProvider` (enrolar en la transacción) | `src/Bootstrapper/SiigoCredentialChangeGuard.cs` |
| `InvoicingCompanyDirectory` | `src/Bootstrapper/SiigoCompanyDirectory.cs` |
| `SiigoCompanyAssignments` (puerto que reenvía) | `src/Bootstrapper/SiigoConnectionDirectory.cs` |
| Clave de módulo y su migración | `TenantModuleKeys.Coordinadora` y `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/Migrations/20261203171804_AddCoordinadoraModuleKey.cs`; relleno: `20261007081219_AddTenantModules.cs` |
| Migración de permisos y su prueba | `src/Modules/Authorization/.../Migrations/20260914194321_RenamePermissionsToOrders.cs`; `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/AuthorizationPermissionsMigrationTests.cs` |
| Prueba de migración hasta un punto (`IMigrator`) | `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductPricesMigrationTests.cs` |
| Carrera con el candado de empresa | `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/CompanyReferenceLockApiTests.cs` |
| Harness de integración (tenant, módulos, conexión de Siigo, empresa) | `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/` (`FactoryFor`, `RegisterTenantAsync`, `EnableSiigoAsync`, `LinkSiigoConnectionAsync`, `CreateCompanyAsync`, `CreateClient`) |
| Purga y su prueba | `tests/Modules/Coordinadora/Modules.Coordinadora.IntegrationTests/CoordinadoraTenantDataPurgerTests.cs` |
| Permisos en `CompositionRootTests` | `TheCoordinadoraPermissionsRequireTheModuleAndGoToAdminAndAdvisor` en `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` |
| Evidencia de API | `tests/Shared/ApiEvidence.cs`; uso en `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: el `Up` nunca borra datos (las tres migraciones son aditivas; la de Authorization es un `UPDATE`
  que sólo agrega y se informa al owner antes del merge); TDD con RED y GREEN literales; no inventar (D-1 a D-6 en §8); commits
  con `Session:` y `Co-Authored-By:`; nada a `main`, nada de push; specs y contratos no piden aprobación (las desviaciones se
  nombran en el cierre).
- `CLAUDE.md` § Convenciones del backend: BFF (`status` y `missingSteps` calculados, colecciones siempre presentes, enums por
  nombre, motivo escrito en el DTO); aislamiento de tenant en doble capa, 403 nunca 404; **un permiso nuevo necesita dos
  mitades**; ningún status a mano (`ApiExceptionHandler`); traducir errores de base en Infrastructure por **nombre de índice**;
  auditoría en la misma transacción.
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición; `dotnet build ... | tail` esconde el exit code;
  rutas absolutas del worktree y `git status --short` también en el checkout principal; `Api.exe` bloquea las de integración.
- `.claude/rules/companies.md`: una tabla nueva que nombra una empresa sin FK entra en `CompanyUsageChecker` y en la unidad de
  trabajo de su módulo (`ReferenceSource`, candado compartido); las carreras se prueban tomando el candado exclusivo a mano.
- `.claude/rules/sql-entre-modulos.md`: `CompanyUsageChecker` se amarra con `CompanyUsageCheckerTests` (Bootstrapper.UnitTests) y
  `CompanyDeletionApiTests.TheRealUsageCheckerRunsAgainstTheMigratedSchema`; la migración `InitialInvoicing` lee
  `siigo.settings (tenant_id, company_id, connection_id)` e `integrations.connections (id, tenant_id)` por nombre: entrada nueva.
- `.claude/rules/tenancy-y-servicios.md`: tabla nueva con `tenant_id` → `ITenantDataPurger` o `TenantDeletionCoverageTests`
  falla; un permiso nuevo en una plantilla sólo llega a tenants nuevos, partirlo o duplicarlo exige migración de datos sobre
  `authorization.roles` (precedente `RenamePermissionsToOrders`); `EveryRoleTemplateIsASubsetOfAdmin`; el stub concede por
  `X-Permissions`.
- `.claude/rules/build-y-despliegue.md`: expand/contract, **corte** por la clave de módulo; `dotnet ef migrations add <Nombre>
  --project src/Modules/<Modulo>/Modules.<Modulo>.Infrastructure --context <Modulo>DbContext -o Persistence/Migrations`; la
  inicialización nueva dentro de `RunUnderStartupLockAsync`; ningún hosted service ni singleton con estado nuevo
  (`MultiReplicaInventory` no cambia); lock files de cada `.csproj` nuevo y de los que cambian.
- `.claude/rules/siigo.md`: la emisión sigue con sus reglas (DIAN apagado, `error_detail`, marca manual); `IsOpen` = `Pending` o
  `Unknown`.
- `.claude/rules/infra-valkey-sesiones.md`: los permisos cambiados por SQL tardan ≤ 60 s en verse.
- `.claude/rules/pruebas-y-entorno-local.md`: lógica en `*.UnitTests`; Postgres sólo para base o HTTP; integración filtrada por
  nombre; Kiri en Windows con `-e DOCKER_HOST=npipe://./pipe/kiri`.

## 5. Archivos

Producción, Invoicing (nuevos):

- `src/Modules/Invoicing/Modules.Invoicing.Domain/Modules.Invoicing.Domain.csproj`: capa de dominio.
- `src/Modules/Invoicing/Modules.Invoicing.Domain/CompanyInvoicingProvider.cs`: la asignación con su versión.
- `src/Modules/Invoicing/Modules.Invoicing.Domain/InvoicingStatus.cs`: el estado y su regla.
- `src/Modules/Invoicing/Modules.Invoicing.Domain/InvoicingErrorCodes.cs`: códigos.
- `src/Modules/Invoicing/Modules.Invoicing.Domain/InvoicingDomainException.cs`: 422 con campo.
- `src/Modules/Invoicing/Modules.Invoicing.Application/Modules.Invoicing.Application.csproj` (con `InternalsVisibleTo` de
  `Modules.Invoicing.UnitTests`).
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingPermissions.cs`: los tres permisos.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingAuthorization.cs`: tenant, permiso y módulo.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingPorts.cs`: proveedor, empresas, repositorio, unidad de trabajo,
  auditoría y sus records.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingDtos.cs`: DTO con su nota BFF.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingCompanies.cs`: listar, opciones, asignar y su validador.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingAssignments.cs`: `AssignmentWriter` y el servicio público.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingOpenInvoicesException.cs`: el 409 con la lista.
- `src/Modules/Invoicing/Modules.Invoicing.Application/InvoicingAuditActions.cs`: acción y recurso.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Modules.Invoicing.Infrastructure.csproj`.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/InvoicingInfrastructureExtensions.cs`: registro.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/InvoicingDatabaseInitializer.cs`: `MigrateAsync`.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingDbContext.cs`: mapeo de la tabla y auditoría.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingDbContextFactory.cs`: factory de diseño.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/CompanyInvoicingProviderRepository.cs`: repositorio.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingUnitOfWork.cs`: candado, transacción, traducción.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingAuditPublisher.cs`: auditoría atómica.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/InvoicingTenantDataPurger.cs`: purga.
- `src/Modules/Invoicing/Modules.Invoicing.Infrastructure/Persistence/Migrations/<ts>_InitialInvoicing.cs` (+ `.Designer.cs`,
  `InvoicingDbContextModelSnapshot.cs`): tabla y relleno.
- `src/Modules/Invoicing/Modules.Invoicing.Api/Modules.Invoicing.Api.csproj` y `InvoicingEndpoints.cs`: las rutas.
- `packages.lock.json` de cada `.csproj` nuevo.

Producción, existentes que cambian:

- `src/Modules/Tenancy/Modules.Tenancy.Domain/TenantModuleKey.cs`: clave `invoicing` y su dependencia.
- `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/TenancyDbContext.cs`: `CHECK` con `invoicing`.
- `src/Modules/Tenancy/Modules.Tenancy.Infrastructure/Persistence/Migrations/<ts>_AddInvoicingModuleKey.cs` (+ Designer y
  snapshot): `CHECK` y relleno.
- `src/Modules/Authorization/Modules.Authorization.Infrastructure/Persistence/Migrations/<ts>_GrantInvoicingPermissions.cs` (+
  Designer y snapshot): permisos a los roles guardados.
- `src/Modules/Authorization/Modules.Authorization.Application/PermissionVocabulary.cs`: categoría «Facturación electrónica».
- `src/Modules/Siigo/Modules.Siigo.Application/SiigoPermissions.cs`: equivalentes.
- `src/Modules/Siigo/Modules.Siigo.Application/SiigoAuthorization.cs`: permiso o equivalente, módulo `siigo` o `invoicing`.
- `src/Modules/Siigo/Modules.Siigo.Application/SiigoPorts.cs`: `ISiigoCompanyAssignments`, métodos nuevos de repositorios.
- `src/Modules/Siigo/Modules.Siigo.Domain/SiigoSettings.cs`: `ReleaseCompany`.
- `src/Modules/Siigo/Modules.Siigo.Application/Settings/AssignSiigoCompany.cs`: delega la escritura.
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoiceSupport.cs`: conexión por el puerto.
- `src/Modules/Siigo/Modules.Siigo.Application/Invoicing/SiigoInvoicingFacts.cs` (nuevo): conexiones, pasos, facturas abiertas.
- `src/Modules/Siigo/Modules.Siigo.Application/Settings/SiigoCompanyMirror.cs` (nuevo): espejo de la asignación.
- `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoSettingsRepository.cs`: `FindByConnectionForInvoiceAsync`.
- `src/Modules/Siigo/Modules.Siigo.Infrastructure/Persistence/SiigoInvoiceRepository.cs`: `ListOpenByConnectionAsync`.
- `src/Bootstrapper/Registration/InvoicingRegistration.cs` (nuevo): módulo, adaptadores, permisos, políticas.
- `src/Bootstrapper/Registration/SiigoRegistration.cs`: políticas «cualquiera de», servicios y adaptador nuevos.
- `src/Bootstrapper/Registration/AuthorizationRegistration.cs`: `admin`, `billing`, llamadas.
- `src/Bootstrapper/QepServiceCollectionExtensions.cs`: módulo, infraestructura, adaptadores.
- `src/Bootstrapper/SiigoInvoicingProvider.cs` (nuevo): Siigo como proveedor de facturación.
- `src/Bootstrapper/SiigoCompanyAssignments.cs` (nuevo): la ruta vieja y la emisión hacia Invoicing.
- `src/Bootstrapper/InvoicingCompanyDirectory.cs` (nuevo): empresas para Invoicing.
- `src/Bootstrapper/SiigoBatchItemInvoker.cs`: permiso viejo o nuevo.
- `src/Bootstrapper/CompanyUsageChecker.cs`: `invoicing.company_providers`.
- `src/Bootstrapper/Bootstrapper.csproj` (+ lock): referencias a Invoicing.
- `src/Api/Api.csproj` (+ lock) y `src/Api/Program.cs`: rutas e inicialización después de Siigo.
- `Backend.slnx`: cuatro capas y dos proyectos de pruebas.
- `README.md`: sección del módulo (esquema, rutas, permisos, migraciones, corte) e `invoicing` en la lista de claves.
- `docs/glosario.md`: los dos términos.
- `.claude/rules/sql-entre-modulos.md`: entrada de la migración `InitialInvoicing` y de la fila nueva de `CompanyUsageChecker`.
- `.claude/rules/companies.md`: fila de `InvoicingUnitOfWork` en la tabla de fuentes.

Pruebas:

- `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/Modules.Invoicing.UnitTests.csproj` (+ lock): proyecto nuevo.
- `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/CompanyInvoicingProviderTests.cs`: asignar, quitar, versión, estado.
- `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/AssignInvoicingProviderHandlerTests.cs` (+ `InvoicingTestDoubles.cs`):
  reglas del `PUT` con puertos dobles.
- `tests/Modules/Invoicing/Modules.Invoicing.UnitTests/InvoicingAssignmentsTests.cs`: semántica de la ruta vieja.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/Modules.Invoicing.IntegrationTests.csproj` (+ lock).
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingApiHarness.cs`: base migrada, tenant con `siigo` e
  `invoicing`, conexiones de Siigo, empresas, clientes por permisos.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingCompaniesApiTests.cs`: listar, opciones, asignar, quitar,
  errores, con evidencia.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingConcurrencyApiTests.cs`: CA-3.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingOpenInvoicesApiTests.cs`: CA-4.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingMigrationTests.cs`: CA-1 (relleno).
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingTenantDataPurgerTests.cs`: purga.
- `tests/Modules/Invoicing/Modules.Invoicing.IntegrationTests/InvoicingCompanyReferenceLockApiTests.cs`: candado de empresa.
- `tests/Modules/Siigo/Modules.Siigo.IntegrationTests/SiigoInvoicingCompatibilityApiTests.cs` (nuevo): CA-2 y CA-5 por las rutas
  `/siigo`.
- `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoAuthorizationTests.cs` (nuevo): permiso y módulo equivalentes.
- `tests/Modules/Siigo/Modules.Siigo.UnitTests/SiigoInvoicingFactsTests.cs` (nuevo): pasos faltantes y estados abiertos.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/InvoicingModuleKeyMigrationTests.cs` (nuevo): CA-1 (módulo).
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/AuthorizationPermissionsMigrationTests.cs`: CA-1 (permisos).
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/TenantModuleKeysTests.cs`: 29 claves, `invoicing` la última.
- `tests/Modules/Tenancy/Modules.Tenancy.UnitTests/OperatorReadHandlerTests.cs`,
  `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/TenantModulesApiTests.cs`, `OperatorConsoleApiTests.cs`,
  `SeedStartupTests.cs`: las listas de claves con `invoicing`.
- `tests/Bootstrapper/Bootstrapper.UnitTests/CompanyUsageCheckerTests.cs` y
  `tests/Modules/Companies/Modules.Companies.IntegrationTests/CompanyDeletionApiTests.cs`
  (`TheRealUsageCheckerRunsAgainstTheMigratedSchema`): la tabla nueva.
- `tests/ArchitectureTests/ArchitectureTests/InvoicingLayerTests.cs` (nuevo): capas y CA-6.
- `tests/ArchitectureTests/ArchitectureTests/SiigoLayerTests.cs`: `Modules.Invoicing` prohibido (CA-6).
- `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs`: permisos de Invoicing y equivalentes de Siigo.
- `tests/ArchitectureTests/ArchitectureTests/ArchitectureTests.csproj` (+ lock): referencias a las cuatro capas.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: claves del validador nuevo, si
  `ValidationErrorKeyTests` las lista.

## 6. Pasos

Tres bloques, un implementador cada uno, en orden; cada tarea es un commit. RED de compilación con la salida del build, sin
contenedores; integración filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`). La evidencia la escribe la prueba nombrada
con `ApiEvidence.WriteAsync("<archivo>.json", request, body, response)` en `TestResults/evidencia/` de la raíz del worktree, con
datos del seed del harness y nombres inventados («Café La Montaña SAS», NIT 900123456; «Distribuidora Norte SAS», NIT 901222333;
conexiones «Siigo principal» y «Siigo norte»). Nunca datos reales.

### Bloque 1: esqueleto, clave de módulo, permisos y arquitectura (CA-2 parcial, CA-6)

**Tarea 1.1: el módulo existe y no ve a Siigo (CA-6).** Primero:

- `InvoicingLayerTests` (nuevo, calco de `ProjectsLayerTests` con `InvoicingPermissions`, `CompanyInvoicingProvider`,
  `InvoicingInfrastructureExtensions`, `InvoicingEndpoints`): `DomainDoesNotReferenceOuterLayers`,
  `ApplicationDoesNotReferenceInfrastructureOrApi`, `InfrastructureDoesNotReferenceApi`,
  `ApplicationDoesNotReferencePersistenceLibraries`, `ApplicationOnlyReferencesTenancyAmongTheBusinessModules` y
  `InvoicingDoesNotReferenceSiigo` (ningún ensamblado de Invoicing depende de un tipo `Modules.Siigo*`). RED: no compila.
- `SiigoLayerTests.SiigoDoesNotReferenceInvoicing`: `Modules.Invoicing` en la lista de prefijos prohibidos de los cuatro
  ensamblados de Siigo. RED: no compila (no existe `Modules.Invoicing`).

Cambio: las cuatro capas mínimas (`.csproj`, `InvoicingPermissions`, `InvoicingErrorCodes`, `CompanyInvoicingProvider` mínimo,
`InvoicingInfrastructureExtensions` vacío, `InvoicingEndpoints` sin rutas), `Backend.slnx`, `ArchitectureTests.csproj`, locks.

**Tarea 1.2: clave de módulo `invoicing`.** Primero, en `TenantModuleKeysTests`:

- `AllKeepsTheContractOrder`: la lista termina en `"coordinadora", "invoicing"`.
- `InvoicingIsTheLastKnownKeyOutsideTheDefaults` (reemplaza a `CoordinadoraIsTheLastKnownKeyOutsideTheDefaults`, que pasa a
  afirmar que `coordinadora` es la penúltima): `Parse("invoicing")` es `TenantModuleKeys.Invoicing`, es `All[^1]`, `All.Count ==
  29`, no está en `DefaultForNewTenants`, `DependenciesOf(Invoicing) == [Orders]`.
- `PayrollIsAKnownKeyOutsideTheDefaults`: `Count == 29`.

Cambio: `TenantModuleKey.cs`, `TenancyDbContext` (`CHECK`), migración `AddInvoicingModuleKey` (`CHECK` + relleno, §2) y las listas
de `OperatorReadHandlerTests`, `TenantModulesApiTests`, `OperatorConsoleApiTests`, `SeedStartupTests`. Después:

- `InvoicingModuleKeyMigrationTests.EveryTenantWithSiigoGetsInvoicingWithTheSameStatus` (**CA-1**, `IMigrator` hasta la migración
  anterior, como `AuthorizationPermissionsMigrationTests`): tenant A con `siigo` `active`, tenant B con `siigo` `inactive`,
  tenant C sin `siigo`; tras `AddInvoicingModuleKey`, A tiene `invoicing` `active` con `source = 'backfill'`, B `inactive`, C
  ninguna; correr la migración otra vez no duplica (`ON CONFLICT`).
- `InvoicingModuleKeyMigrationTests.RevertingRemovesTheInvoicingRows`: el `Down` deja `tenant_modules` como antes.

**Tarea 1.3: permisos nuevos, dos mitades, y equivalencia en `/siigo` (CA-2).** Primero, en `CompositionRootTests`:

- `TheInvoicingPermissionsRequireTheModuleAndGoToAdminAndBilling`: `[SettingsManage, InvoiceIssue, CallsRead]` es
  `["invoicing.settings.manage", "invoicing.invoice.issue", "invoicing.calls.read"]`; `RequiredModules == [Invoicing]`; los tres
  en `admin` y en `FactoryPermissions(provider, "billing")`; ninguno en `advisor` ni `cashier`.
- `TheInvoicingPermissionsHaveTheirPolicies`: `GetPolicyAsync` no es `null` para los tres.
- `TheSiigoEquivalentsAreTheInvoicingPermissions`: `SiigoPermissions.SettingsManageEquivalent == InvoicingPermissions.SettingsManage`
  y los otros dos.
- `TheSiigoPoliciesAcceptTheInvoicingEquivalent` (`[Theory]` con los tres pares): el `ClaimsAuthorizationRequirement` de la política
  `siigo.x` admite `siigo.x` **y** `invoicing.x`.
- En `SiigoAuthorizationTests`: `OnlyTheNewPermissionPasses` (usuario con `invoicing.settings.manage` y sin `siigo.*`, módulo
  `siigo` prendido → no lanza); `OnlyTheInvoicingModulePasses` (módulo `invoicing` prendido y `siigo` apagado → no lanza);
  `NeitherModuleIsTheModuleNotEnabled403` (→ `RequestForbiddenException` con `tenancy.module_not_enabled`);
  `NeitherPermissionIs403`.

Cambio: `InvoicingRegistration` (permisos y políticas), `AuthorizationRegistration` (`admin`, `billing`, llamadas),
`PermissionVocabulary`, `SiigoPermissions` (equivalentes), `SiigoRegistration.AddSiigoModulePolicies`, `SiigoAuthorization`,
`SiigoBatchItemInvoker`. Después siguen en verde `PermissionPolicyCoverageTests`, `EveryRoleTemplateIsASubsetOfAdmin`,
`EveryActionAndCategoryHasALabel` y `EveryPermissionConstantDeclaresItsModules`.

**Tarea 1.4: los roles guardados reciben el permiso nuevo (CA-1).** Primero, en `AuthorizationPermissionsMigrationTests`:

- `ARoleWithSiigoPermissionsAlsoGetsTheInvoicingOnes`: rol `['catalog.product.read', 'siigo.invoice.issue',
  'siigo.settings.manage']` → tras `GrantInvoicingPermissions` termina en `[..., 'invoicing.invoice.issue',
  'invoicing.settings.manage']`, conservando los anteriores en su orden; un rol sin `siigo.*` no cambia; un rol que ya tenía
  `invoicing.invoice.issue` no lo duplica.
- `RevertingGrantInvoicingPermissionsRemovesOnlyTheInvoicingCodes`.

Cambio: migración `GrantInvoicingPermissions` (`Up` con `array_append` condicionado, `Down` con `array_remove`).

### Bloque 2: la asignación en Invoicing (CA-1 relleno, CA-3, CA-4, CA-5 por la ruta nueva)

**Tarea 2.1: dominio y reglas del `PUT` sin base.** Primero:

- `CompanyInvoicingProviderTests.AssignSetsProviderAndConnectionAndBumpsTheVersion`;
  `ClearLeavesBothNullAndBumpsTheVersion`; `StatusIsNotInvoicingWithoutProviderIncompleteWithMissingStepsReadyOtherwise`
  (`[Theory]` con los tres casos).
- `AssignInvoicingProviderHandlerTests` (dobles de los puertos):
  - `AnotherTenantIsDeniedBeforeTouchingTheRepository` → `RequestForbiddenException` `authorization.denied`, repositorio sin
    llamadas.
  - `ACompanyOutsideTheTenantIsForbidden` → 403.
  - `AStaleVersionIs412` (`ExpectedVersion = 0` con fila en versión 2 → `RequestConcurrencyException` `concurrency.conflict`).
  - `AConnectionNoProviderListsIsConnectionInvalidOnConnectionId` → `InvoicingDomainException` con `FieldErrors` `{"ConnectionId"}`.
  - `AnInactiveCompanyCannotGetAProvider` → `company_invalid`; quitarle el proveedor sí se puede.
  - `AConnectionOfAnotherCompanyIsConnectionTaken` → `ResourceConflictException` `invoicing.assignment.connection_taken`.
  - `OpenInvoicesOnTheReleasedConnectionAre409WithTheListAndNothingIsSaved` (**CA-4**): proveedor doble con dos facturas
    abiertas → `InvoicingOpenInvoicesException` con `openInvoices` de dos elementos (`orderId`, `orderNumber`, `status`), y el
    doble de la unidad de trabajo sin `SaveChanges` ni transacción, y `ApplyAssignmentAsync` sin llamadas.
  - `RemovingTheProviderAlsoChecksOpenInvoices` (**CA-4**, `connectionId: null`).
  - `TheSameConnectionAgainWritesNothing`.
  - `AssigningCallsBothProvidersInsideTheTransactionAndAudits`: `ApplyAssignmentAsync` recibe `(company, released A, assigned
    B)`, después del guardado y antes del commit; auditoría `invoicing.assignment.changed` una vez.
- `InvoicingAssignmentsTests` (ruta vieja, **CA-5**): `MovingAConnectionClearsItsPreviousCompany` (A de X a Y → X sin proveedor, Y
  con A); `ACompanyWithAnotherLiveConnectionIsCompanyTaken`; `ACompanyWhoseConnectionWasDeletedIsReassigned`;
  `OpenInvoicesOnTheMovedConnectionAre409`.

Cambio: `CompanyInvoicingProvider` completo, `InvoicingStatus`, `InvoicingDomainException`, puertos, DTO, `InvoicingCompanies.cs`,
`InvoicingAssignments.cs`, `InvoicingOpenInvoicesException`, `InvoicingAuthorization`, `InvoicingAuditActions`, registro en
`AddInvoicingModule`.

**Tarea 2.2: persistencia, rutas y proveedor Siigo.** Primero (unitarias de Siigo):

- `SiigoInvoicingFactsTests.MissingStepsListsTheIncompleteStepsWithoutCompanyNorProducts`: configuración con comprobante y sin
  impuestos ni vendedores, conexión `Active` → `["Taxes", "Payments", "Sellers"]`; conexión `NeedsAttention` → empieza por
  `"Credentials"`.
- `SiigoInvoicingFactsTests.OpenInvoicesMapPendingToSendingAndUnknownToToConfirm`: una `Pending`, una `Unknown`, una `Stamped` →
  dos, con `Sending` y `ToConfirm`, y el número de pedido de `ListLabelsAsync`.

Después, integración con `InvoicingApiHarness` (tenant con `siigo` e `invoicing`, dos conexiones de Siigo, dos empresas):

- `InvoicingCompaniesApiTests.ListShowsEachCompanyWithItsProviderAndStatus`: «Café La Montaña SAS» asignada a «Siigo principal»
  (versión ≥ 1, `provider: { key: "siigo", name }`, `status` `Incomplete` con sus `missingSteps`) y «Distribuidora Norte SAS» con
  `provider`/`connection` nulos, `version` 0, `status` `NotInvoicing`, `missingSteps` `[]`; `hasConnections` `true`. Evidencia:
  `invoicing_companies_list.json`.
- `InvoicingCompaniesApiTests.WithoutConnectionsHasConnectionsIsFalse` (mesa `2v-despues-sin-conexiones`).
- `InvoicingCompaniesApiTests.OptionsOfferFreeConnectionsAndTheOwnOne` (mesa `3-despues-elegir`): para la empresa sin proveedor,
  sólo «Siigo norte»; para «Café La Montaña SAS», las dos. Evidencia: `invoicing_company_options.json`.
- `InvoicingCompaniesApiTests.PutAssignsAndReturnsTheRow` (**CA-5**): `PUT` con `If-Match: 0` y «Siigo norte» → 200 con la fila,
  `ETag` con la versión nueva; `siigo.settings.company_id` de «Siigo norte» es la empresa (espejo); una fila en `audit.entries`.
  Evidencia: `invoicing_company_provider_put.json`.
- `InvoicingCompaniesApiTests.PutNullRemovesTheProvider`: 200 `NotInvoicing`; el espejo queda en `null`. Evidencia:
  `invoicing_company_provider_removed.json`.
- `InvoicingCompaniesApiTests.ATakenConnectionIs409` (**CA-3**). Evidencia: `invoicing_company_provider_connection_taken.json`.
- `InvoicingCompaniesApiTests.AnUnknownConnectionIs422OnConnectionId`: `errors["connectionId"]`. Evidencia:
  `invoicing_company_provider_connection_invalid.json`.
- `InvoicingCompaniesApiTests.AStaleIfMatchIs412` y `WithoutIfMatchIs428`.
- `InvoicingCompaniesApiTests.ACompanyOfAnotherTenantIs403` y `WithTheModuleOffIs403ModuleNotEnabled`.

Cambio: `InvoicingDbContext`, factory, repositorio, `InvoicingUnitOfWork`, `InvoicingAuditPublisher`, inicializador, migración
`InitialInvoicing` (sólo tabla, el relleno en 2.4), `InvoicingEndpoints`, `Program.cs`, `Api.csproj`, `Bootstrapper.csproj`,
`SiigoInvoicingFacts`, `SiigoCompanyMirror`, `SiigoSettings.ReleaseCompany`, `ListOpenByConnectionAsync`, `SiigoInvoicingProvider`,
`InvoicingCompanyDirectory`, registro, locks.

**Tarea 2.3: carreras (CA-3 y CA-4).** Primero:

- `InvoicingConcurrencyApiTests.TwoCompaniesCannotTakeTheSameConnectionAtOnce` (**CA-3**): dos `PUT` en paralelo
  (`Task.WhenAll`) de dos empresas con la misma conexión → exactamente un 200 y un 409 `connection_taken`; una sola fila con esa
  conexión en `invoicing.company_providers` y una sola en `siigo.settings`.
- `InvoicingConcurrencyApiTests.TheOldAndTheNewRouteCannotGiveTheSameConnectionToTwoCompanies` (**CA-3**): un `PUT` nuevo de la
  empresa X y un `PUT` viejo de la conexión hacia Y en paralelo → una sola empresa termina con la conexión; el otro responde 409
  o 412; nunca dos.
- `InvoicingOpenInvoicesApiTests.ChangingWithAnInvoiceBeingSentIs409WithTheList` (**CA-4**): factura `Pending` sembrada en
  `siigo.invoices` con la conexión vigente → 409 `invoicing.assignment.open_invoices`, `openInvoices[0]` con `orderId`,
  `orderNumber` y `status: "Sending"`; la fila, su versión y `siigo.settings` no cambian. Evidencia:
  `invoicing_company_provider_open_invoices.json`.
- `InvoicingOpenInvoicesApiTests.RemovingWithAnInvoiceToConfirmIs409` (**CA-4**, `Unknown` → `ToConfirm`).
- `InvoicingCompanyReferenceLockApiTests.AssigningWaitsForACompanyBeingDeleted`: con el candado exclusivo de la empresa tomado a
  mano (`CompanyReferenceLock.Protocol.KeyFor`, como `CompanyReferenceLockApiTests` de Siigo), el `PUT` no responde en 500 ms;
  al borrar la empresa y soltar, responde 422 `invoicing.assignment.company_invalid`.

Cambio: lo que falte en la traducción de `InvoicingUnitOfWork` y el orden de la verificación de facturas (antes de la
transacción).

**Tarea 2.4: relleno desde Siigo, uso de la empresa y purga (CA-1).** Primero:

- `InvoicingMigrationTests.EachSiigoCompanyIsAssignedToItsConnection` (**CA-1**, `IMigrator` de `InvoicingDbContext` sobre una
  base con Siigo e Integrations ya migrados): dos `siigo.settings` con `company_id`, una sin empresa, una cuya conexión ya no
  existe → tras `InitialInvoicing`, dos filas `provider_key = 'siigo'` con su `connection_id` y `version = 1`; ninguna de las
  otras dos.
- `InvoicingMigrationTests.TheBackfilledRowsAppearInTheList`: después del relleno, `GET /invoicing/companies` muestra la empresa
  con su conexión. Evidencia: `invoicing_companies_after_migration.json`.
- `CompanyUsageCheckerTests` (réplica manual): una fila con conexión cuenta; una «Sin proveedor» no.
- `CompanyDeletionApiTests.TheRealUsageCheckerRunsAgainstTheMigratedSchema` sigue en verde con la tabla nueva.
- `InvoicingTenantDataPurgerTests.ThePurgeLeavesNoInvoicingRowOfTheTenantAndKeepsTheOther`; `TenantDeletionCoverageTests` en
  verde.

Cambio: relleno en `InitialInvoicing` (regenerada: `migrations remove` + `add`), `CompanyUsageChecker`, `InvoicingTenantDataPurger`,
entradas de `.claude/rules/sql-entre-modulos.md` y `.claude/rules/companies.md`.

### Bloque 3: Siigo sobre la asignación común (CA-2, CA-5)

**Tarea 3.1: la ruta vieja escribe en la misma asignación (CA-5).** Primero, en `SiigoInvoicingCompatibilityApiTests`:

- `TheOldRouteWritesTheSameAssignment` (**CA-5**): `PUT /siigo/connections/{A}/company` → 200 con el DTO de hoy;
  `GET /invoicing/companies` muestra la empresa con A; `invoicing.company_providers` y `siigo.settings` coinciden. Evidencia:
  `siigo_company_put_old_route.json`.
- `BothRoutesLeaveTheSameRows` (**CA-5**): la misma asignación por la ruta nueva en otro tenant deja las mismas filas
  (`provider_key`, `connection_id`, `siigo.settings.company_id`).
- `TheOldRouteMovesTheConnectionFromItsPreviousCompany`: A de X a Y → X `NotInvoicing`.
- `TheOldRouteKeepsCompanyTakenAndCompanyInvalid`: 409 `siigo.settings.company_taken` y 422 `siigo.settings.company_invalid`
  como hoy.
- `TheOldRouteRefusesWithOpenInvoices` → 409 `invoicing.assignment.open_invoices`.

Cambio: `ISiigoCompanyAssignments`, `SiigoCompanyAssignments` (Bootstrapper), `AssignSiigoCompanyHandler` (delega y relee).

**Tarea 3.2: Siigo emite con la asignación vigente (CA-5).** Primero:

- `SiigoInvoicingCompatibilityApiTests.InvoicingFollowsTheCurrentAssignment` (**CA-5**): empresa con A configurada; se reasigna a
  B por la ruta nueva; la vista previa / emisión del pedido de esa empresa usa B (el `connection_id` de la factura creada es B,
  con el doble de Siigo del harness). Sin asignación → 422 `siigo.invoice.no_connection`.

Cambio: `SiigoInvoiceSupport.LoadAsync` por el puerto, `FindByConnectionForInvoiceAsync`.

**Tarea 3.3: nadie pierde acceso (CA-1, CA-2).** Primero:

- `SiigoInvoicingCompatibilityApiTests.ARoleWithOnlyTheNewPermissionsUsesTheSiigoRoutes` (**CA-2**): cliente con
  `invoicing.settings.manage`, `invoicing.invoice.issue`, `invoicing.calls.read` y sin `siigo.*` → 200 en `GET
  /siigo/connections/{id}/settings`, en la vista previa de factura y en las fallas de llamadas. Evidencia:
  `siigo_settings_with_invoicing_permission.json`.
- `ARoleWithOnlyTheOldPermissionsStillWorks` (**CA-1**, frontend viejo): con `siigo.*` → 200 en las mismas.
- `WithOnlyTheInvoicingModuleTheSiigoRoutesAnswer` y `WithNeitherModuleTheSiigoRoutesAre403`.
- `TheBatchInvokerAcceptsTheNewPermission`: un ítem de tanda de un miembro con sólo `invoicing.invoice.issue` se emite.

Cambio: lo que falte (registro, `SiigoBatchItemInvoker`). Al cierre del bloque: `README.md`, `docs/glosario.md`, y la clase
completa de cada proyecto de integración tocado, una vez.

Cobertura: CA-1 → 1.2, 1.4, 2.4, 3.3; CA-2 → 1.3, 3.3; CA-3 → 2.2, 2.3; CA-4 → 2.1, 2.3, 3.1; CA-5 → 2.1, 2.2, 3.1, 3.2; CA-6
→ 1.1.

## 7. Atajos prohibidos

- Referenciar `Modules.Siigo.*` desde Invoicing o `Modules.Invoicing.*` desde Siigo, o comparar `ProviderKey == "siigo"` dentro
  de Invoicing: todo pasa por `IInvoicingProvider`.
- Copiar las reglas del `PUT` en la ruta vieja: las dos pasan por `AssignmentWriter`.
- Escribir `siigo.settings.company_id` fuera de la transacción de Invoicing, o en un `SaveChanges` aparte que pueda quedar a
  medias.
- Enrolar el `SiigoDbContext` del request en la transacción (en vez del scope hijo).
- Verificar las facturas abiertas después de guardar, o devolver el 409 sin la lista.
- Resolver la unicidad sólo en el handler (consulta previa) sin el índice `IX_company_providers_tenant_connection` y su
  traducción por nombre; o traducir por `SqlState 23505` sin mirar el índice.
- Un permiso nuevo sin su política, o políticas registradas por escaneo.
- Un `Up` con `DELETE`, `TRUNCATE`, `DROP` o un `UPDATE` que pise o quite un valor; mover la asignación con `UPDATE siigo.settings`.
- Olvidar `CompanyUsageChecker`, `ReferenceSource` o el purgador, o sumarlos a `TenantDeletionPendingData`.
- Responder 404 para una empresa o conexión de otro tenant.
- Pruebas tautológicas (afirmar lo que el doble devuelve) o dobles dentro del módulo bajo prueba; afirmar sólo el status sin la
  fila, el espejo y la auditoría.
- Saltarse el RED o escribir la prueba después del código.
- Evidencia tomada a mano.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

Decisiones tomadas en este spec (no se reabren sin motivo escrito):

- **D-1.** `missingSteps` es la lista de nombres de pasos del proveedor (`"Credentials"`, `"Document"`, `"Taxes"`,
  `"Payments"`, `"Sellers"` para Siigo), en el orden del asistente; la pantalla muestra «Faltan N pasos» con su largo.
- **D-2.** `status` de facturas abiertas: `Pending` → `"Sending"`, `Unknown` → `"ToConfirm"`. Las tandas no se miran aparte: un
  ítem `Sending` o `ToConfirm` ya tiene su factura `Pending` o `Unknown`.
- **D-3.** 422 `invoicing.assignment.company_invalid` (campo `companyId`) para empresa inactiva o borrada en la carrera.
- **D-4.** El listado trae las empresas activas y las inactivas que todavía tienen proveedor (para poder quitarlo); orden por
  nombre.
- **D-5.** `version` de las filas rellenadas = 1; una fila «Sin proveedor» se conserva con nulos.
- **D-6.** Prender `siigo` después de esta migración no prende `invoicing` (la tarjeta sólo pide el relleno); queda para el
  operador.

Al criterio del implementador:

- Nombres internos de helpers, el orden exacto de los `using` y el reparto de records entre `InvoicingPorts.cs` e
  `InvoicingDtos.cs`.
- Cómo relee `AssignSiigoCompanyHandler` la configuración tras el puerto (`Entry.ReloadAsync` o una lectura sin rastreo).
- El texto exacto de los mensajes de error, en español tuteando, sin cambiar los códigos.
- Si `ValidationErrorKeys.snapshot.txt` necesita las claves del validador nuevo (lo dice `ValidationErrorKeyTests`).
- El nombre visible del proveedor: el que ya expone `IntegrationProviders.Siigo`.

Requiere autorización del owner (se registra en el cierre, no bloquea): `InvoicingLayerTests.cs` nuevo; `SiigoLayerTests.cs`,
`CompositionRootTests.cs` y, si cambia, `ValidationErrorKeys.snapshot.txt` modificados; referencias nuevas de `Bootstrapper` y
`Api` a `Modules.Invoicing.*`; la migración `GrantInvoicingPermissions` (un `UPDATE` que sólo agrega) y el despliegue con corte.

Riesgo residual aceptado: entre que la emisión lee la asignación y crea la factura, un `PUT` puede cambiar el proveedor; la factura
queda con la conexión que leyó (se guarda en `siigo.invoices.connection_id`) y la rebanada 2 la mueve. Risk: medio (migración con
corte y espejo entre dos esquemas).
