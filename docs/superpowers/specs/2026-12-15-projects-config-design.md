# Proyectos: módulo y configuración (roles, tipos de servicio y plantillas de alcance)

Tarjeta: Trello 487 (<https://trello.com/c/INMa7nCC>), «[backend] Proyectos: módulo y configuración (roles, tipos de servicio y
plantillas)». Rebanada 1 de 6 de la necesidad <https://trello.com/c/UvP1xZpE>. Rama: `feature/projects-config` (desde `develop`
`4105a2f2d`). Habilita la tarjeta [frontend] <https://trello.com/c/bk8lkgEZ>. Migraciones: **una, aditiva** (`InitialProjects`: esquema
`projects` con tres tablas nuevas), sin corte. La clave de módulo `projects` ya existe (`TenantModuleKeys.Projects`, spec 2026-11-26)
y el `CHECK` de `tenancy.tenant_modules` ya la admite (`TenancyDbContext.cs:165`): Tenancy no se toca.

## 1. Qué y por qué

Pedido literal de la tarjeta:

> Nace el módulo `Modules.Projects` con su configuración: roles con tarifa por hora, tipos de servicio apoyados en el catálogo y
> plantillas de alcance. La cotización de proyecto los necesita para estimar y poner precio.

Contrato de la tarjeta (prefijo `/api/v1/tenants/{tenantId}/projects`; leer exige `projects.read`, escribir `projects.manage`):

- `GET /roles` → `[{ id, name, hourlyRate, archived, quotationCount }]`. `hourlyRate` es `null` sin `projects.manage`.
- `PUT /roles` `{ roles: [{ id, name, hourlyRate, archived }] }`: guarda la lista entera en ese orden. La pantalla genera el `id` de
  uno nuevo. Un rol guardado que falta en el cuerpo es `validation.failed` en `Roles`: se archiva, no se borra.
- `GET`, `POST /service-types` · `PUT /service-types/{id}` `{ name, variantId, isDefault }` · `POST /service-types/{id}/archive` y
  `/restore`. Respuesta: `{ id, name, productId, variantId, variantName, variantCode, taxPercentage, taxKind, siigoCode, isDefault,
  variantAvailable, archived }`. `siigoCode` es `null` sin el módulo `siigo` o sin vínculo. IVA y Siigo son de sólo lectura: salen
  del catálogo.
- `GET`, `POST /scope-templates` · `GET`, `PUT`, `DELETE /scope-templates/{id}`: `{ name, content: { phases[{ name, optional,
  items[] }], items[], assumptions, exclusions } }`; ítem `{ text, detail, estimates[{ roleId, hours }] }`. La lista trae
  `phaseCount` e `itemCount`. Nunca precios.
- Errores 422: `projects.role.name_taken`, `projects.service_type.name_taken`, `projects.service_type.variant_invalid`,
  `validation.failed` con `errors`. Módulo apagado: `403 tenancy.module_not_enabled`.
- Límites: nombre de rol y de tipo, 1 a 80; de plantilla, 1 a 120; 30 fases y 300 ítems.

Criterios de aceptación (copiados de la tarjeta):

- **CA-1.** `PUT /roles` crea, renombra, cambia tarifa, archiva, restaura y conserva el orden.
- **CA-2.** Un nombre vacío marca su fila (`errors["Roles[1].Name"]`, «Escribe el nombre del rol.») y uno repetido, sin distinguir
  mayúsculas, responde `projects.role.name_taken`.
- **CA-3.** Con sólo `projects.read` ninguna respuesta trae la tarifa; otra empresa recibe 403.
- **CA-4.** Marcar un tipo por defecto desmarca el anterior; una variante que no es un servicio activo se rechaza.
- **CA-5.** Los dos permisos van en `admin` y en ninguna plantilla de rol. La purga de la empresa borra las tablas del módulo.

Además del contrato (sin criterio propio, pero el spec los cubre con prueba): plantillas de alcance de punta a punta, archivar y
restaurar un tipo, `siigoCode` con y sin módulo, y `403 tenancy.module_not_enabled` con el módulo apagado.

Fuera de esta rebanada: la cotización (2), las tareas (3), el precio (4). `quotationCount` responde 0 hasta la 2.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa «10 · Configuración: roles, tarifas y plantillas».
Necesidad: https://trello.com/c/UvP1xZpE
Evidencia: API

## 2. Diseño

Términos de la tarjeta (mandan; `docs/glosario.md` todavía no los tiene y los suma el commit `docs:` del cierre en `develop`, como
en el spec `2026-12-13-store-pickup-points-design.md`):

- **Rol** (`ProjectRole`): perfil que trabaja en un proyecto, con su tarifa por hora. _Evitar:_ cargo, rol de permisos. — nuevo
- **Tarifa** (`HourlyRate`): valor de una hora de un rol. — nuevo
- **Tipo de servicio** (`ServiceType`): nombre con que se cobra un ítem, apoyado en una variante de servicio del catálogo. — nuevo
- **Plantilla de alcance** (`ScopeTemplate`): fases, ítems y horas reutilizables, sin precios. — nuevo

Términos del glosario que se usan: **Empresa** (`Tenant`), **Eliminación de empresa** (`TenantDeletion`).

En código:

| Término | Nombre en código | Capa / módulo | Patrón |
| --- | --- | --- | --- |
| Rol | `ProjectRole` (entidad, tabla `projects.roles`) y `ProjectRoleCatalog.Replace` (reemplazo entero) | Projects.Domain + Infrastructure | Catálogo reemplazado entero, sin versión, como `ReasonCatalog.Replace` de Pipeline |
| Tarifa | `ProjectRole.HourlyRate` (`numeric(14,2)`) | Projects.Domain | Campo sensible que se oculta por permiso, como `CatalogCostAccess.CanRead` |
| Tipo de servicio | `ServiceType` (agregado, tabla `projects.service_types`) | Projects.Domain + Infrastructure | Agregado con archivar y restaurar, como `Supplier` activar y desactivar |
| Variante de servicio del catálogo | `IProjectsCatalogLookup` (puerto) → `ProjectsCatalogLookup` (Bootstrapper) | Projects.Application / Bootstrapper | Puerto del módulo con adaptador en el composition root, como `QuotationProductPricingLookup` |
| Producto de Siigo de la variante | `IProjectsSiigoCodes` (puerto) → `ProjectsSiigoCodes` (Bootstrapper, SQL crudo sobre `siigo.variant_links`) | Projects.Application / Bootstrapper | Adaptador con SQL crudo entre módulos, como `SiigoOpenInvoiceCheck` |
| Plantilla de alcance | `ScopeTemplate` (agregado, tabla `projects.scope_templates`) y `ScopeTemplateContent` (`jsonb`) | Projects.Domain + Infrastructure | Foto estructurada en `jsonb` con conversor y comparador, como `ProjectScope` de Quotations |
| Empresa / Eliminación de empresa | `ProjectsTenantDataPurger` (`ITenantDataPurger`) | Projects.Infrastructure | Purgador por módulo, como `LoansTenantDataPurger` |

### Lo verificado en el código

- **La clave de módulo existe.** `TenantModuleKeys.Projects = "projects"` (`src/Modules/Tenancy/Modules.Tenancy.Domain/TenantModuleKey.cs`),
  depende de `Quotations` y `Orders`, fuera de `DefaultForNewTenants`. Hoy sólo la usa `ProjectModuleGuard` de Quotations. No hay
  ningún `Modules.Projects.*` ni permiso `projects.*` en el código.
- **`403 tenancy.module_not_enabled` exige permisos de núcleo.** Con `RequiredModules: [Projects]`, `ModuleEntitlementMask` quita el
  permiso con el módulo apagado y el 403 sale sin ese código (comentario de `LoansAuthorization` y de `AiPermissions`). El contrato
  pide el código, así que los dos permisos van con `RequiredModules: []` y `OfferedWith = [ModuleKeys.Projects]` (regla de
  `.claude/rules/tenancy-y-servicios.md`; la exige `CompositionRootTests.EveryCorePermissionOutsideThePlatformDeclaresItsCapability`),
  y cada handler llama `TenantModuleGuard.EnsureEnabledAsync(..., TenantModuleKeys.Projects, ...)` después del tenant y el permiso,
  como `LoansAuthorization.EnsureAsync`.
- **`admin` vive en código.** `RoleDefinition("admin", ...)` en `src/Bootstrapper/Registration/AuthorizationRegistration.cs` es una
  lista explícita; sumar ahí los dos permisos no necesita migración. Las plantillas (`RoleTemplateKeys`: `advisor`, `billing`,
  `cashier`, `scheduling_manager`, `scheduling_provider`, `warehouse_supervisor`, `warehouse_operator`, `employee`) no los llevan.
- **Categoría con nombre.** `PermissionVocabulary.CategoryLabels` (`src/Modules/Authorization/Modules.Authorization.Application/PermissionVocabulary.cs`)
  necesita la categoría nueva o `CompositionRootTests.EveryActionAndCategoryHasALabel` falla. `Shape.Entity` debe casar con
  `^[a-z]+\.[a-z_]+$` (`EveryEntityKeyIsModuleDotEntity`).
- **Servicio activo.** `ProductKind.Service` (`BuildingBlocks.Domain/Catalog/ProductKind.cs`). «Activa» es variante **y** producto
  activos (`CatalogVariantReads.IsSellable`; mismo criterio en `SiigoVariantCatalog`). El IVA es la tasa del producto
  (`Product.TaxRateId` → `TaxRate.VatPercentage`, `TaxRate.Type`), leída con `CatalogVariantReads.LoadTaxPercentagesAsync`.
  `ProjectScopeApplication.ResolveServiceAsync` de Quotations ya aplica la misma regla («no existe, es de otro tenant, está inactivo o
  no es un servicio» → un solo código).
- **El vínculo con Siigo es por conexión.** `siigo.variant_links` tiene llave `(connection_id, variant_id)` y columnas `tenant_id`,
  `siigo_product_code`, `linked_at` (`SiigoDbContext.ConfigureVariantLink`). Un tenant puede tener varias conexiones (una por
  compañía). Los `DbSet` de `SiigoDbContext` son `internal`: Bootstrapper lee Siigo con SQL crudo (`SiigoOpenInvoiceCheck`).
- **Las claves de `errors` salen en camelCase.** `ApiExceptionHandler` normaliza cada clave con `ErrorKeyCasing.ToCamelCasePath`:
  `Roles[1].Name` llega al cliente como `roles[1].name` (ver «Desviaciones del contrato»).
- **Nombres únicos.** Pipeline guarda motivos y etapas «reemplazados enteros» sin índice único de nombre: la unicidad sin distinguir
  mayúsculas la hace el dominio (`ReasonCatalog.Replace`, `SalesPipeline.Validate`). Catalog sí usa índice único sobre
  `normalized_name` calculado (`lower(name)`, `HasComputedColumnSql(..., stored: true)`) y lo traduce por nombre en
  `CatalogUnitOfWork` (`IX_price_lists_tenant_normalized_name`).
- **Auditoría atómica.** `LoansAuditPublisher` escribe `AuditEntry` en su propio `DbContext` (proyección de `audit.entries` con
  `AuditDbContext.ConfigureEntry(modelBuilder, ownsTable: false)`), en la misma unidad de trabajo que el cambio.
- **Purga.** Toda tabla nueva con `tenant_id` va en el `ITenantDataPurger` de su módulo; si no, `TenantDeletionCoverageTests`
  (Tenancy.IntegrationTests) falla. `TenantDataPurgerRows` (tests/Shared) cuenta las filas por tabla declarada.
- **Evidencia.** `tests/Shared/ApiEvidence.cs` (`ApiEvidence.WriteAsync(name, request, body, response)`) ya entra a todo
  `*.IntegrationTests` por `tests/Directory.Build.props`.
- **El catálogo ya filtra servicios.** `GET /catalog/products?kind=Service` (`ProductEndpoints.cs:148`) es lo que la pantalla usa para
  elegir la variante; esta rebanada no agrega un buscador propio.

### Piezas por capa

**Projects.Domain** (`src/Modules/Projects/Modules.Projects.Domain/`, sólo referencia `BuildingBlocks.Domain`)

- `ProjectsErrorCodes`: `RoleNameTaken = "projects.role.name_taken"`, `ServiceTypeNameTaken = "projects.service_type.name_taken"`,
  `ServiceTypeVariantInvalid = "projects.service_type.variant_invalid"`, `ValidationFailed = "validation.failed"` (literales del
  contrato).
- `ProjectsDomainException : DomainException, IHasFieldErrors` (calco de `StoreDomainException`: código, mensaje y mapa opcional de
  campos; sobrecarga con `innerException` para lo que traduce Infrastructure).
- `ProjectRole`: `Guid Id`, `Guid TenantId`, `string Name`, `decimal HourlyRate`, `bool IsArchived`, `int Position`, `CreatedAt`,
  `UpdatedAt`. Constantes `NameMaxLength = 80`, `MaxHourlyRate = 999_999_999_999.99m`. Fábrica `Create(tenantId, id, name, rate,
  archived, position, now)` y `Place(name, rate, archived, position, now)`; recortan el nombre y lanzan `ArgumentException` fuera de
  los topes (la red del dominio: el 422 con campo lo da antes el validador).
- `ProjectRoleInput(Guid Id, string Name, decimal HourlyRate, bool Archived)`.
- `ProjectRoleCatalog.Replace(Guid tenantId, IReadOnlyCollection<ProjectRole> current, IReadOnlyList<ProjectRoleInput> inputs,
  DateTimeOffset now)` → `IReadOnlyList<ProjectRole>` (los nuevos, para que el repositorio los agregue). Constante `MaxRoles = 100`.
  En este orden: más de `MaxRoles` → `ValidationFailed` con `errors["Roles"]`; un id repetido en el cuerpo → `ValidationFailed` con
  `errors["Roles"]`; un rol guardado que no viene → `ValidationFailed` con `errors["Roles"]` («Un rol guardado no se borra:
  márcalo como archivado.»); dos nombres iguales tras recortar, sin distinguir mayúsculas (`StringComparer.OrdinalIgnoreCase`) →
  `RoleNameTaken` con `errors["Roles[i].Name"]` en cada repetido después del primero. Después: el que existe se `Place` con su
  posición (índice + 1); el que no, se crea. Archivar y restaurar son el mismo `Place` con `archived` distinto.
- `ServiceVariantSnapshot(Guid VariantId, Guid ProductId, string Name, string Code)`: la foto de la variante al guardar, para pintar el
  tipo si la variante desaparece del catálogo. `Name` con `SnapshotText.Fit(..., 200)`, `Code` de hasta 60 (el
  `Product.CodeMaxLength` de Catalog).
- `ServiceType`: `Guid Id`, `Guid TenantId`, `string Name`, `ServiceVariantSnapshot Variant` (owned), `bool IsDefault`,
  `bool IsArchived`, `long Version`, `CreatedAt`, `UpdatedAt`. `NameMaxLength = 80`. `Create(tenantId, name, variant, now)`,
  `Update(name, variant, now)`, `MarkDefault(now)` (archivado → `ValidationFailed` con `errors["IsDefault"]`, «Restaura el tipo antes
  de marcarlo por defecto.»), `UnmarkDefault(now)`, `Archive(now)` (también desmarca), `Restore(now)`. Toda escritura sube
  `Version`.
- `ScopeEstimate(Guid RoleId, decimal Hours)`, `ScopeItem(string Text, string? Detail, IReadOnlyList<ScopeEstimate> Estimates)`,
  `ScopePhase(string Name, bool Optional, IReadOnlyList<ScopeItem> Items)`, `ScopeTemplateContent(IReadOnlyList<ScopePhase> Phases,
  IReadOnlyList<ScopeItem> Items, string Assumptions, string Exclusions)` con `PhaseCount` e `ItemCount` (`[JsonIgnore]`; ítems de
  las fases más los sueltos). Los records con listas sobrescriben `Equals`/`GetHashCode` como `ProjectPhase` de Quotations. Ningún
  campo de precio.
- `ScopeTemplateLimits`: `NameMaxLength = 120`, `Phases = 30`, `Items = 300` (cuenta fases + sueltos), `PhaseNameMaxLength = 200`,
  `ItemTextMaxLength = 2000`, `ItemDetailMaxLength = 4000`, `NotesMaxLength = 4000` (supuestos y exclusiones),
  `MaxHours = 10_000m` (horas > 0, a lo sumo dos decimales). Los cuatro de texto repiten los de `ProjectScopeLimits` de Quotations
  donde existen (200, 2000): Projects no ve Quotations, y la rebanada 2 copia la plantilla a la cotización.
- `ScopeTemplate`: `Guid Id`, `Guid TenantId`, `string Name`, `ScopeTemplateContent Content`, `long Version`, `CreatedAt`,
  `UpdatedAt`. `Create(tenantId, name, content, now)`, `Update(name, content, now)`.

**Projects.Application** (referencia `Projects.Domain`, `Modules.Tenancy.Application`, `BuildingBlocks.Application`, FluentValidation;
ningún otro módulo de negocio)

- `ProjectsPermissions`: `Read = "projects.read"`, `Manage = "projects.manage"` (literales del contrato; ver «Desviaciones»).
- `ProjectsAuthorization.EnsureAsync(IExecutionContext, ITenantModules, Guid tenantId, string permission, CancellationToken)`: tenant
  de la ruta distinto del activo o permiso faltante → `RequestForbiddenException("authorization.denied", ...)` (403, nunca 404);
  después `TenantModuleGuard.EnsureEnabledAsync(..., TenantModuleKeys.Projects, ...)`. Y `CanSeeRates(IExecutionContext)` =
  `HasPermission(ProjectsPermissions.Manage)`.
- `ProjectsNotFound`: `ServiceType(id)` → `ResourceNotFoundException("projects.service_type.not_found", ...)`,
  `ScopeTemplate(id)` → `("projects.scope_template.not_found", ...)`. La búsqueda va acotada al tenant: uno de otro tenant ya fue
  403 por la autorización.
- `ProjectsAuditActions`: `RolesReplaced = "projects.roles.replaced"`, `ServiceTypeCreated|Updated|Archived|Restored =
  "projects.service_type.created|updated|archived|restored"`, `ScopeTemplateCreated|Updated|Deleted =
  "projects.scope_template.created|updated|deleted"`; `Resources`: `role_list`, `service_type`, `scope_template`.
- Puertos: `IProjectRoleRepository` (`ListAsync(tenantId)` en orden de posición, `Add`), `IServiceTypeRepository` (`ListAsync`,
  `FindAsync(tenantId, id)`, `FindDefaultAsync(tenantId)`, `Add`), `IScopeTemplateRepository` (`ListSummariesAsync`, `FindAsync`,
  `Add`, `Remove`), `IProjectsUnitOfWork` (`SaveChangesAsync`, `BeginTransactionAsync` → `IProjectsTransaction`),
  `IProjectsAuditPublisher` (`Publish(tenantId, actorId, action, resourceType, resourceId, outcome, changedFields, occurredAt)`, calco
  de `ILoansAuditPublisher`), `IProjectsCatalogLookup.FindVariantsAsync(Guid tenantId, IReadOnlyCollection<Guid> variantIds,
  CancellationToken)` → `IReadOnlyDictionary<Guid, ProjectsVariantFacts>` y `IProjectsSiigoCodes.FindAsync(Guid tenantId,
  IReadOnlyCollection<Guid> variantIds, CancellationToken)` → `IReadOnlyDictionary<Guid, string>`.
- `ProjectsVariantFacts(Guid VariantId, Guid ProductId, string Name, string Code, bool IsActive, bool IsService, int? TaxPercentage,
  string? TaxKind)`: `Name` es el nombre visible (`CatalogVariantReads.DisplayNameOf`), `IsActive` es variante y producto activos,
  `TaxPercentage`/`TaxKind` son `VatPercentage` y `Type` de la tasa del producto, `null` sin tasa o con una que ya no existe.
- `ProjectsDtos.cs` (comentario BFF en cada DTO):
  - `ProjectRoleDto(Guid Id, string Name, decimal? HourlyRate, bool Archived, int QuotationCount)`: `HourlyRate` `null` sin
    `projects.manage`; `QuotationCount` 0 hasta la rebanada 2 (la pantalla dibuja la columna desde ya). Lista en el orden guardado,
    archivados incluidos.
  - `ReplaceProjectRolesRequest(IReadOnlyList<ProjectRoleRequest?>? Roles)`, `ProjectRoleRequest(Guid? Id, string? Name, decimal?
    HourlyRate, bool? Archived)`.
  - `ServiceTypeWriteRequest(string? Name, Guid? VariantId, bool? IsDefault)`.
  - `ServiceTypeDto(Guid Id, string Name, Guid ProductId, Guid VariantId, string VariantName, string VariantCode, int? TaxPercentage,
    string? TaxKind, string? SiigoCode, bool IsDefault, bool VariantAvailable, bool Archived)`: nombre, código e IVA salen del
    catálogo vigente; si la variante ya no existe, de la foto guardada con `VariantAvailable: false` e IVA `null` (la pantalla marca el
    tipo sin buscarlo). Lista ordenada por nombre sin distinguir mayúsculas, archivados incluidos.
  - `ScopeTemplateWriteRequest(string? Name, ScopeTemplateContentRequest? Content)` con `ScopeTemplateContentRequest(
    IReadOnlyList<ScopePhaseRequest?>? Phases, IReadOnlyList<ScopeItemRequest?>? Items, string? Assumptions, string? Exclusions)`,
    `ScopePhaseRequest(string? Name, bool? Optional, IReadOnlyList<ScopeItemRequest?>? Items)`, `ScopeItemRequest(string? Text,
    string? Detail, IReadOnlyList<ScopeEstimateRequest?>? Estimates)`, `ScopeEstimateRequest(Guid? RoleId, decimal? Hours)`.
  - `ScopeTemplateSummaryDto(Guid Id, string Name, int PhaseCount, int ItemCount)` (lista por nombre) y
    `ScopeTemplateDto(Guid Id, string Name, ScopeTemplateContentDto Content)` con la misma forma del cuerpo, listas siempre presentes
    (vacías, nunca `null`) y `Assumptions`/`Exclusions` como texto (`""` si no hay).
- Roles: `ListProjectRolesQuery(TenantId)` / handler (`projects.read`; oculta la tarifa con `CanSeeRates`);
  `ReplaceProjectRolesCommand(TenantId, Request)` + `ReplaceProjectRolesValidator` + handler (`projects.manage`; valida; carga;
  `ProjectRoleCatalog.Replace`; agrega los nuevos; audita `RolesReplaced` con `resourceId = tenantId`; guarda; devuelve la lista).
- `ReplaceProjectRolesValidator`: `Roles` no nulo; cada entrada no nula; `Id` no nulo ni vacío (`Roles[i].Id`); `Name` no vacío tras
  recortar con el mensaje «Escribe el nombre del rol.» (`Roles[i].Name`), a lo sumo 80; `HourlyRate` no nulo, `>= 0`,
  `<= MaxHourlyRate`, dos decimales (`Roles[i].HourlyRate`); `Archived` no nulo (`Roles[i].Archived`). Con `RuleForEach(...).ChildRules`
  la ruta sale `Roles[1].Name`.
- Tipos de servicio: `ListServiceTypesQuery`, `CreateServiceTypeCommand`, `UpdateServiceTypeCommand(TenantId, Id, Request)`,
  `ArchiveServiceTypeCommand` y `RestoreServiceTypeCommand`, con sus handlers; `ServiceTypeWriteValidator` (`Name` 1 a 80 tras
  recortar; `VariantId` no nulo ni vacío; `IsDefault` no nulo).
- `ServiceTypeComposer` (scoped): arma los `ServiceTypeDto` de una lista en un lote: una llamada a `IProjectsCatalogLookup`, y a
  `IProjectsSiigoCodes` sólo si `ITenantModules` dice `siigo` prendido (o el tenant del stub, `FindAsync` en `null`, como
  `TenantModuleGuard`). `VariantAvailable` = la variante existe, `IsActive` e `IsService`.
- `ServiceVariantResolver.ResolveAsync(tenantId, variantId)`: la variante con `IsActive && IsService`, o
  `ProjectsDomainException(ServiceTypeVariantInvalid, ..., errors["VariantId"])` («Elige una variante de servicio activa de tu
  catálogo.»); un solo código para «no existe, es de otro tenant, está inactiva o no es un servicio».
- `CreateServiceTypeHandler`: autoriza, valida, resuelve la variante, crea; con `isDefault`, en una transacción, desmarca el default
  actual (`FindDefaultAsync`) y marca el nuevo; audita; guarda; responde 201 con el DTO.
- `UpdateServiceTypeHandler`: igual, pero **la variante se revalida sólo si cambió** (un tipo cuya variante dejó de estar disponible
  se puede renombrar, como `ProjectScopeApplication`); `isDefault: false` sobre el default lo desmarca.
- `ArchiveServiceTypeHandler` / `RestoreServiceTypeHandler`: `Archive` (desmarca el default) y `Restore`; idempotentes (archivar uno
  archivado responde 200 sin auditar ni subir versión).
- Plantillas: `ListScopeTemplatesQuery`, `GetScopeTemplateQuery`, `CreateScopeTemplateCommand`, `UpdateScopeTemplateCommand`,
  `DeleteScopeTemplateCommand`, con handlers; `ScopeTemplateWriteValidator` con las claves por ruta
  (`Name`, `Content`, `Content.Phases`, `Content.Phases[i].Name`, `Content.Phases[i].Optional`,
  `Content.Phases[i].Items[j].Text|Detail`, `Content.Items[j].Text|Detail`,
  `Content.Phases[i].Items[j].Estimates[k].RoleId|Hours`, `Content.Assumptions`, `Content.Exclusions`): topes de
  `ScopeTemplateLimits`; más de 30 fases → `Content.Phases`; más de 300 ítems en total → `Content`; un `roleId` repetido en un ítem →
  su `Estimates[k].RoleId`.
- `ScopeTemplateRoles.EnsureKnownAsync(tenantId, content)`: cada `roleId` de las estimaciones es un rol del tenant (archivado vale: los
  roles nunca se borran); uno desconocido → `ValidationException` con su ruta `Content...Estimates[k].RoleId` («Ese rol no existe en
  tu configuración.»). Lo llaman crear y editar después del validador.

**Projects.Infrastructure** (referencia `Projects.Application`, `Projects.Domain`, `Audit.Domain`, `Audit.Infrastructure`,
`BuildingBlocks.*`, EF Core y Npgsql, como `Modules.Loans.Infrastructure.csproj`)

- `ProjectsDbContext` (esquema `projects`, historial `__ef_migrations_history` en `projects`):
  - `AuditDbContext.ConfigureEntry(modelBuilder, ownsTable: false)` y `DbSet<AuditEntry> AuditEntries` (internal).
  - `projects.roles`: `id` (PK `PK_roles`, `ValueGeneratedNever`), `tenant_id`, `name` (80), `hourly_rate` `numeric(14,2)`,
    `is_archived`, `position`, `created_at`, `updated_at`; índice `IX_roles_tenant_position (tenant_id, position)`. **Sin índice
    único de nombre** (ver «Alternativas»). `CHECK` `hourly_rate >= 0`.
  - `projects.service_types`: `id` (PK), `tenant_id`, `name` (80), `normalized_name` calculada `lower(name)` stored, `variant_id`,
    `product_id`, `variant_name` (200), `variant_code` (60), `is_default`, `is_archived`, `version` `bigint` concurrency token,
    `created_at`, `updated_at`; `IX_service_types_tenant_normalized_name` único `(tenant_id, normalized_name)` (archivados incluidos);
    `IX_service_types_tenant_default` único `(tenant_id)` con filtro `is_default`. Sin FK a `catalog` (otro esquema, referencia
    blanda).
  - `projects.scope_templates`: `id` (PK), `tenant_id`, `name` (120), `content` `jsonb` con `ValueConverter` y `ValueComparer` por JSON
    (calco de `QuotationsDbContext.ConfigureProject`), `version` `bigint` concurrency token, `created_at`, `updated_at`; índice
    `IX_scope_templates_tenant (tenant_id)`.
- `ProjectsDbContextFactory` (calco de `LoansDbContextFactory`).
- Repositorios `ProjectRoleRepository`, `ServiceTypeRepository`, `ScopeTemplateRepository`; todo método recibe `tenantId`.
- `ProjectsUnitOfWork.SaveChangesAsync`, en este orden de `catch`: `DbUpdateConcurrencyException` → `RequestConcurrencyException(
  "concurrency.conflict", ...)` (412); `23505` en `IX_service_types_tenant_normalized_name` → `ProjectsDomainException(
  ServiceTypeNameTaken, ..., errors["Name"])` (422); `23505` en `IX_service_types_tenant_default` → `RequestConcurrencyException(
  "concurrency.conflict", ...)` (412: dos «por defecto» a la vez; el segundo relee); `23505` en `PK_roles` →
  `ProjectsDomainException(ValidationFailed, ..., errors["Roles"])` (el id que generó la pantalla ya es de un rol de otra empresa).
  Discrimina por nombre de índice, nunca sólo por `SqlState` (calco de `SuppliersUnitOfWork.IsUniqueViolationOf`).
  `BeginTransactionAsync` como `SuppliersUnitOfWork`.
- `ProjectsAuditPublisher` (calco de `LoansAuditPublisher`, `Source = "projects"`).
- `ProjectsTenantDataPurger`: `Source = "projects"`, `Stage = TenantDataPurgeStage.Default` (nadie referencia sus tablas por FK),
  `Tables` = `roles`, `service_types`, `scope_templates` del esquema `projects`; `CountAsync` → `TenantDataCounts.Zero`; `PurgeAsync`
  borra las tres por `tenant_id`.
- `ProjectsInfrastructureExtensions.AddProjectsInfrastructure` (DbContext, repositorios, unidad de trabajo, auditoría y
  `ITenantDataPurger`) y `ProjectsDatabaseInitializer.InitializeProjectsDatabaseAsync`.
- Migración `InitialProjects` (`dotnet ef migrations add InitialProjects --project src/Modules/Projects/Modules.Projects.Infrastructure
  --context ProjectsDbContext -o Persistence/Migrations`): `Up` = `EnsureSchema("projects")` + tres `CreateTable` + índices. `Down` =
  tres `DropTable`. Nada de `UPDATE`, `DELETE` ni `DROP` en el `Up`.

**Projects.Api**

- `ProjectsEndpoints.MapProjectsEndpoints`: grupo `/api/v1/tenants/{tenantId:guid}/projects`, `WithTags("Projects")`; `GET /roles`,
  `GET /service-types`, `GET /scope-templates`, `GET /scope-templates/{id:guid}` con `RequireAuthorization(ProjectsPermissions.Read)`;
  `PUT /roles`, `POST /service-types` (201), `PUT /service-types/{id:guid}`, `POST /service-types/{id:guid}/archive`,
  `POST /service-types/{id:guid}/restore`, `POST /scope-templates` (201), `PUT /scope-templates/{id:guid}`,
  `DELETE /scope-templates/{id:guid}` (204) con `RequireAuthorization(ProjectsPermissions.Manage)`. `Produces`/`ProducesProblem` como
  `SupplierEndpoints`. Ningún status armado a mano.

**Bootstrapper**

- `Registration/ProjectsRegistration.cs`: `AddProjectsModule` (cada handler y el `ServiceTypeComposer`, `ServiceVariantResolver`,
  `ScopeTemplateRoles` a mano, más `AddValidatorsFromAssemblyContaining<ReplaceProjectRolesValidator>()`), `AddProjectsModuleAdapters`
  (`IProjectsCatalogLookup` → `ProjectsCatalogLookup`, `IProjectsSiigoCodes` → `ProjectsSiigoCodes`),
  `AddProjectsModulePermissions` (dos `PermissionDefinition`: «Ver proyectos» / «Permite ver los roles, los tipos de servicio y las
  plantillas de alcance de proyectos, sin las tarifas.», riesgo `low`; «Gestionar proyectos» / «Permite configurar los roles con su
  tarifa, los tipos de servicio y las plantillas de alcance de proyectos.», riesgo `medium`; categoría `"Proyectos"`,
  `RequiredModules: []`, `OfferedWith = [ModuleKeys.Projects]`, `Shape = new("projects.project", "Proyectos", "read"|"manage")`) y
  `AddProjectsModulePolicies` (una política por permiso con `AddPermissionRequirement`: sin ella el síntoma es 500, no 403).
- `AuthorizationRegistration.cs`: los dos permisos en la lista de `admin` (comentario: «Spec 2026-12-15 (proyectos, rebanada 1): de
  núcleo; la capacidad projects la revisa cada handler. De fábrica sólo en admin.»), `AddProjectsModulePermissions()` y
  `.AddProjectsModulePolicies()`.
- `QepServiceCollectionExtensions.cs`: `AddProjectsModule()`, `AddProjectsInfrastructure(configuration)`, `AddProjectsModuleAdapters()`.
- `ProjectsCatalogLookup(IProductRepository, IOptionDefinitionRepository, ITaxRateRepository)`: `FindVariantsByIdsAsync` +
  `CatalogVariantReads.Select`, `DisplayNameOf`, `IsSellable`, `LoadTaxPercentagesAsync`; el `Type` de la tasa sale del mismo
  `ITaxRateRepository.ListAsync`. Una consulta por lote.
- `ProjectsSiigoCodes(SiigoDbContext)`: SQL crudo `SELECT DISTINCT ON (variant_id) variant_id, siigo_product_code FROM
  siigo.variant_links WHERE tenant_id = @tenant AND variant_id = ANY(@ids) ORDER BY variant_id, linked_at DESC` (con varias
  conexiones gana el vínculo más reciente). Comentario con el acoplamiento por nombre de columnas y la prueba que lo amarra.

**Authorization.Application**: `PermissionVocabulary.CategoryLabels["Proyectos"] = "Proyectos"`.

**Api**: `Api.csproj` referencia `Modules.Projects.Api` y `Modules.Projects.Infrastructure`; `Program.cs` mapea
`MapProjectsEndpoints()` y llama `InitializeProjectsDatabaseAsync` dentro del candado de arranque, después de Loans (comentario:
después de Audit porque escribe en `audit.entries`; sin FK a otros esquemas).

### Desviaciones del contrato

- **Claves de `errors` en camelCase.** La tarjeta escribe la ruta CLR (`Roles[1].Name`, `validation.failed` en `Roles`). Por el cable
  salen `errors["roles[1].name"]` y `errors["roles"]`: `ApiExceptionHandler` normaliza toda clave con `ErrorKeyCasing.ToCamelCasePath`,
  igual que en el resto de formularios, y el frontend ya lee así cada 422. No se cambia el manejador para este módulo. Las pruebas
  afirman la clave del cable.

Nada más se aparta. Lo que el contrato no fija y este spec decide (códigos 404, 412 por carrera, `taxKind`, topes no dichos) está en §8
como decisión tomada, no como desviación.

### Alternativas descartadas

- **Camino corto: permisos con `RequiredModules: [Projects]`, como Suppliers y Loans.** Con el módulo apagado el 403 sale sin
  `tenancy.module_not_enabled`, que el contrato pide. Se usan permisos de núcleo con `OfferedWith`, como Ai y Pipeline.
- **Camino corto: la configuración dentro de `Modules.Quotations`**, como la cotización de proyecto de noviembre. La necesidad decidió
  un módulo nuevo para la configuración; además Quotations no tiene dónde colgar roles ni plantillas sin mezclar su agregado.
- **Camino corto: copiar IVA y código de Siigo en el tipo de servicio (editables).** El contrato los quiere de sólo lectura desde el
  catálogo; una copia quedaría vieja al cambiar la tasa o el vínculo.
- **Leer Siigo con un puerto o una referencia al módulo Siigo.** Projects.Application no ve otros módulos de negocio
  (`ProjectsLayerTests`), y los `DbSet` de `SiigoDbContext` son `internal`: el precedente es SQL crudo en Bootstrapper
  (`SiigoOpenInvoiceCheck`), registrado en `.claude/rules/sql-entre-modulos.md`.
- **Índice único sobre el nombre del rol.** El `PUT` reemplaza la lista entera: intercambiar dos nombres en un guardado choca a mitad
  del `UPDATE` fila por fila con un índice no diferible y saldría un `name_taken` falso. La unicidad la garantiza
  `ProjectRoleCatalog.Replace` sobre la lista completa, como `ReasonCatalog.Replace` de Pipeline.
- **Borrar el rol que no viene en el cuerpo** (como `SalesPipeline.ReplaceStages`): el contrato dice que se archiva; un rol borrado
  dejaría colgando las horas de las plantillas y, desde la rebanada 2, de las cotizaciones.
- **Plantillas en tablas normalizadas (fases, ítems, estimaciones).** Es una foto que viaja y se reemplaza entera y nunca se consulta
  por campo: `jsonb` como `ProjectScope` de Quotations.
- **Frenar el borrado de la variante en Catalog si un tipo la usa** (`CatalogVariantUsageChecker`): el contrato ya prevé
  `variantAvailable`; un tipo de servicio no es historia que proteger, y el tipo se puede apuntar a otra variante.
- **Un endpoint propio para buscar variantes de servicio:** `GET /catalog/products?kind=Service` ya existe; el contrato no lo pide.
- **`taxKind` como enum inventado (`Taxed`/`Exempt`):** no existe en el catálogo; se expone `TaxRate.Type`, que sí existe (§8).

## 3. Código a imitar

| Pieza nueva | Imitar |
| --- | --- |
| Proyectos `.csproj` de las cuatro capas | `src/Modules/Loans/Modules.Loans.{Domain,Application,Infrastructure,Api}/*.csproj` |
| `ProjectsLayerTests.cs` | `tests/ArchitectureTests/ArchitectureTests/LoansLayerTests.cs` (incluida `ApplicationOnlyReferencesTenancyAmongTheBusinessModules`) |
| `ProjectsRegistration.cs` (handlers, adaptadores, permisos, políticas) | `src/Bootstrapper/Registration/SuppliersRegistration.cs`; permisos de núcleo con `OfferedWith`: `src/Bootstrapper/Registration/AiRegistration.cs` (líneas 104-170) |
| `ProjectsAuthorization` (tenant, permiso y módulo) | `src/Modules/Loans/Modules.Loans.Application/LoansAuthorization.cs` |
| Ocultar la tarifa por permiso | `src/Modules/Catalog/Modules.Catalog.Application/CatalogCostAccess.cs` |
| `ProjectRoleCatalog.Replace` | `ReasonCatalog.Replace` en `src/Modules/Pipeline/Modules.Pipeline.Domain/PipelineReason.cs` |
| `ProjectsDomainException` con campos | `src/Modules/Store/Modules.Store.Domain/StoreDomainException.cs` |
| Validador con `RuleForEach` y rutas por índice | `ReplacePipelineStagesValidator` en `src/Modules/Pipeline/Modules.Pipeline.Application/Settings.cs` |
| `ServiceType` con archivar/restaurar y endpoints `/archive` `/restore` | `Supplier` + `ActivateSupplier.cs` / `DeactivateSupplier.cs` + `SupplierEndpoints.cs` |
| Servicio activo del catálogo con un solo código | `ProjectScopeApplication.ResolveServiceAsync` en `src/Modules/Quotations/Modules.Quotations.Application/ProjectScopeApplication.cs` |
| `ProjectsCatalogLookup` | `src/Bootstrapper/QuotationProductPricingLookup.cs` (`FindManyAsync`) y `src/Bootstrapper/CatalogVariantReads.cs` |
| `ProjectsSiigoCodes` (SQL crudo sobre Siigo) | `src/Bootstrapper/SiigoOpenInvoiceCheck.cs` |
| `normalized_name` calculado + índice único + traducción | `ConfigurePriceLists` en `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/CatalogDbContext.cs` y `CatalogUnitOfWork.cs` |
| `ProjectsUnitOfWork` (traducción por nombre de índice, transacción) | `src/Modules/Suppliers/Modules.Suppliers.Infrastructure/Persistence/SuppliersUnitOfWork.cs` |
| `content` `jsonb` con conversor y comparador | `ConfigureProject` en `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsDbContext.cs` (líneas 395-421) |
| Records con listas y `Equals` | `ProjectPhase` en `src/Modules/Quotations/Modules.Quotations.Domain/ProjectScope.cs` |
| Auditoría atómica | `src/Modules/Loans/Modules.Loans.Infrastructure/Persistence/LoansAuditPublisher.cs` y `LoansDbContext.cs` |
| Purgador y su prueba | `LoansTenantDataPurger.cs` y `tests/Modules/Loans/Modules.Loans.IntegrationTests/LoansTenantDataPurgerTests.cs` |
| `DbContextFactory`, inicializador, extensiones | `LoansDbContextFactory.cs`, `LoansDatabaseInitializer.cs`, `LoansInfrastructureExtensions.cs` |
| Harness de integración (tenant con módulos, permisos por `X-Permissions`) | `tests/Modules/Loans/Modules.Loans.IntegrationTests/LoansApiHarness.cs` |
| 403 de otra empresa y módulo apagado | `tests/Modules/Loans/Modules.Loans.IntegrationTests/LoansAccessApiTests.cs` |
| Crear un servicio en el catálogo desde una prueba | `ProjectQuotationsApiTests.CreateServiceAsync` en `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationsApiTests.cs` |
| Permisos en `CompositionRootTests` | `TheAiPermissionsAreCoreAndGoOnlyToAdmin`, `TheAiPermissionsHaveTheirPolicies` y `TheCorePermissionsOfACapabilityAreOfferedOnlyWithIt` en `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` |
| Evidencia de API | `tests/Shared/ApiEvidence.cs`; uso en `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerApiTests.cs` |
| Sección del módulo en el README | `README.md` línea 6737 (préstamos) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend:
  - **Un permiso nuevo necesita dos mitades**: la constante en `ProjectsPermissions` y su política en `AddProjectsModulePolicies` de
    `src/Bootstrapper/Registration/ProjectsRegistration.cs`, registradas a mano una por una (sin la política, 500 y no 403).
  - **Aislamiento de tenant, doble capa, 403 nunca 404**: ruta con `{tenantId:guid}` y política, y además `ProjectsAuthorization` en
    cada handler antes de tocar el repositorio; todo método de repositorio recibe `tenantId`.
  - **Texto libre con validador de FluentValidation aunque el dominio valide**: `ReplaceProjectRolesValidator`,
    `ServiceTypeWriteValidator`, `ScopeTemplateWriteValidator`; el 422 `validation.failed` lleva el mapa `errors`; ningún status a mano
    (mapeo central en `src/Api/ApiExceptionHandler.cs`).
  - **Traducir errores de base va en Infrastructure, por nombre de índice**: `ProjectsUnitOfWork` discrimina
    `IX_service_types_tenant_normalized_name`, `IX_service_types_tenant_default` y `PK_roles`; Application no referencia EF ni Npgsql
    (`ProjectsLayerTests`).
  - **BFF**: `quotationCount` en 0 y no omitido, colecciones siempre presentes, `hourlyRate: null` en vez de omitir, el motivo escrito
    en cada DTO.
  - **Auditoría en la misma transacción**: `ProjectsAuditPublisher` en `ProjectsDbContext`; las pruebas de escritura afirman la fila de
    `audit.entries`, no sólo el status.
  - **Un módulo nuevo trae su propio `<Modulo>LayerTests.cs`**: `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs`.
- `CLAUDE.md` § Reglas duras: **el `Up` de una migración nunca borra datos** (`InitialProjects` sólo crea esquema, tablas e índices;
  antes del merge se revisa el `Up` y se le informa al owner); TDD con RED y GREEN literales; no inventar (lo no fijado va en §8);
  commits con `Session:` y `Co-Authored-By:`; specs y contratos no piden aprobación (la desviación se nombra en el cierre).
- `CLAUDE.md` § Gotchas generales: editar `.cs` con la herramienta de edición; `dotnet build ... | tail` esconde el exit code;
  rutas absolutas del worktree y `git status --short` también en el checkout principal; `Api.exe` corriendo bloquea las de
  integración.
- `.claude/rules/tenancy-y-servicios.md`:
  - **Eliminar una empresa**: las tres tablas con `tenant_id` van en `ProjectsTenantDataPurger`, o `TenantDeletionCoverageTests` falla;
    etapa `Default` porque ningún otro módulo las referencia por FK.
  - **Un permiso de núcleo cuyo handler revisa una capacidad declara `OfferedWith`**; sólo `admin` es rol de sistema y toda plantilla es
    subconjunto de `admin` (`EveryRoleTemplateIsASubsetOfAdmin`): los permisos no van en ninguna plantilla.
- `.claude/rules/build-y-despliegue.md`: expand/contract (tablas nuevas: aditiva, sin corte); `dotnet ef migrations add` con el
  factory de diseño; la inicialización nueva va dentro de `RunUnderStartupLockAsync`; ningún hosted service nuevo
  (`MultiReplicaInventory` no cambia); lock files: cada `.csproj` nuevo trae su `packages.lock.json` y se commitean los que cambian
  (`Api`, `Bootstrapper`, `ArchitectureTests`) — el `docker build` corre `--locked-mode`.
- `.claude/rules/sql-entre-modulos.md`: `ProjectsSiigoCodes` lee `siigo.variant_links (tenant_id, variant_id, siigo_product_code,
  linked_at)` por nombre; se suma su entrada con la prueba que lo amarra contra el esquema migrado.
- `.claude/rules/quotations-pos-catalog.md`: «la variante por defecto lleva el id del producto» (una prueba que manda el id del
  producto como `variantId` vale para la variante por defecto, no para otra).
- `.claude/rules/pruebas-y-entorno-local.md`: lógica nueva en `*.UnitTests` (dominio, validadores y handlers con puertos dobles); host
  con Postgres sólo para lo que toca base o HTTP; el stub sólo concede permisos de tenancy: cada prueba pide `projects.*` (y
  `catalog.product.manage` para sembrar servicios) por `X-Permissions`; el harness fija `Seed:Enabled=false`; integración filtrada
  por nombre mientras se itera (Docker Desktop en el Mac, Kiri en Windows con `-e DOCKER_HOST=npipe://./pipe/kiri`).
- `.claude/rules/storage-r2.md`: no aplica (el módulo no guarda archivos).

## 5. Archivos

Producción, Projects (nuevos):

- `src/Modules/Projects/Modules.Projects.Domain/Modules.Projects.Domain.csproj`: capa de dominio, sólo `BuildingBlocks.Domain`.
- `src/Modules/Projects/Modules.Projects.Domain/ProjectsErrorCodes.cs`: códigos del contrato.
- `src/Modules/Projects/Modules.Projects.Domain/ProjectsDomainException.cs`: 422 con código y mapa de campos.
- `src/Modules/Projects/Modules.Projects.Domain/ProjectRole.cs`: el rol con su tarifa y su posición.
- `src/Modules/Projects/Modules.Projects.Domain/ProjectRoleCatalog.cs`: `ProjectRoleInput` y el reemplazo entero de la lista.
- `src/Modules/Projects/Modules.Projects.Domain/ServiceType.cs`: el tipo de servicio, `ServiceVariantSnapshot`, default, archivar.
- `src/Modules/Projects/Modules.Projects.Domain/ScopeTemplate.cs`: la plantilla, `ScopeTemplateContent`, fases, ítems, estimaciones y
  `ScopeTemplateLimits`.
- `src/Modules/Projects/Modules.Projects.Application/Modules.Projects.Application.csproj`: con `InternalsVisibleTo` de
  `Modules.Projects.UnitTests`.
- `src/Modules/Projects/Modules.Projects.Application/ProjectsPermissions.cs`: `projects.read` y `projects.manage`.
- `src/Modules/Projects/Modules.Projects.Application/ProjectsAuthorization.cs`: tenant, permiso, módulo y `CanSeeRates`.
- `src/Modules/Projects/Modules.Projects.Application/ProjectsNotFound.cs`: los dos 404 dentro del tenant.
- `src/Modules/Projects/Modules.Projects.Application/ProjectsAuditActions.cs`: acciones y recursos de auditoría.
- `src/Modules/Projects/Modules.Projects.Application/ProjectsPorts.cs`: repositorios, unidad de trabajo, auditoría, catálogo, Siigo y
  `ProjectsVariantFacts`.
- `src/Modules/Projects/Modules.Projects.Application/ProjectsDtos.cs`: requests y DTO con su nota BFF.
- `src/Modules/Projects/Modules.Projects.Application/ProjectRoles.cs`: listar y reemplazar roles, con su validador.
- `src/Modules/Projects/Modules.Projects.Application/ServiceTypes.cs`: listar, crear, editar, archivar, restaurar, validador,
  `ServiceVariantResolver` y `ServiceTypeComposer`.
- `src/Modules/Projects/Modules.Projects.Application/ScopeTemplates.cs`: listar, leer, crear, editar, borrar, validador y
  `ScopeTemplateRoles`.
- `src/Modules/Projects/Modules.Projects.Infrastructure/Modules.Projects.Infrastructure.csproj`.
- `src/Modules/Projects/Modules.Projects.Infrastructure/ProjectsInfrastructureExtensions.cs`: registro de la infraestructura y el
  purgador.
- `src/Modules/Projects/Modules.Projects.Infrastructure/ProjectsDatabaseInitializer.cs`: `MigrateAsync` del esquema.
- `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsDbContext.cs`: mapeo de las tres tablas y la proyección de
  auditoría.
- `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsDbContextFactory.cs`: factory de diseño.
- `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsRepositories.cs`: los tres repositorios.
- `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsUnitOfWork.cs`: guardado, transacción y traducción por
  índice.
- `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsAuditPublisher.cs`: auditoría atómica.
- `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsTenantDataPurger.cs`: purga de la empresa.
- `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/Migrations/<ts>_InitialProjects.cs` (+ `.Designer.cs`,
  `ProjectsDbContextModelSnapshot.cs`): migración aditiva.
- `src/Modules/Projects/Modules.Projects.Api/Modules.Projects.Api.csproj` y `ProjectsEndpoints.cs`: las rutas.
- `packages.lock.json` de cada `.csproj` nuevo.

Producción, existentes que cambian:

- `src/Bootstrapper/Registration/ProjectsRegistration.cs` (nuevo): handlers, adaptadores, permisos y políticas.
- `src/Bootstrapper/Registration/AuthorizationRegistration.cs`: permisos en `admin`, llamada a permisos y políticas.
- `src/Bootstrapper/QepServiceCollectionExtensions.cs`: módulo, infraestructura y adaptadores.
- `src/Bootstrapper/ProjectsCatalogLookup.cs` (nuevo): variantes del catálogo para Projects.
- `src/Bootstrapper/ProjectsSiigoCodes.cs` (nuevo): código de Siigo por variante, SQL crudo.
- `src/Bootstrapper/Bootstrapper.csproj` (+ `packages.lock.json`): referencias a Projects.Application e Infrastructure.
- `src/Modules/Authorization/Modules.Authorization.Application/PermissionVocabulary.cs`: categoría «Proyectos».
- `src/Api/Api.csproj` (+ `packages.lock.json`) y `src/Api/Program.cs`: endpoints e inicialización de la base.
- `Backend.slnx`: las cuatro capas y los dos proyectos de pruebas.
- `README.md`: sección del módulo (esquema, rutas, permisos, migración) y `projects` en la lista de claves de módulo.
- `.claude/rules/sql-entre-modulos.md`: entrada de `ProjectsSiigoCodes`.

Pruebas:

- `tests/Modules/Projects/Modules.Projects.UnitTests/Modules.Projects.UnitTests.csproj` (+ lock): proyecto nuevo.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectRoleCatalogTests.cs`: reemplazo, orden, archivar, nombres, faltantes.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ReplaceProjectRolesValidatorTests.cs`: forma de cada fila.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectRolesHandlerTests.cs` (+ `ProjectsTestDoubles.cs`): tarifa oculta,
  autorización, auditoría.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ServiceTypeTests.cs`: default, archivar, restaurar, versión.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ServiceTypeHandlerTests.cs`: variante inválida, default que se mueve,
  revalidación sólo al cambiar, composición del DTO y `siigoCode`.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ScopeTemplateTests.cs`: conteos e igualdad del contenido.
- `tests/Modules/Projects/Modules.Projects.UnitTests/ScopeTemplateValidatorTests.cs`: topes y rutas, roles desconocidos.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/Modules.Projects.IntegrationTests.csproj` (+ lock): proyecto nuevo.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsApiHarness.cs`: base migrada, tenant con módulos, clientes por
  permisos, servicio del catálogo, vínculo de Siigo.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectRolesApiTests.cs`: CA-1, CA-2, CA-3 de roles, con evidencia.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsAccessApiTests.cs`: otra empresa, módulo apagado, sin permiso.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ServiceTypesApiTests.cs`: CA-4, nombre repetido, archivar, Siigo, con
  evidencia.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ScopeTemplatesApiTests.cs`: CRUD de plantillas, con evidencia.
- `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsTenantDataPurgerTests.cs`: CA-5 (purga).
- `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs` (nuevo): capas del módulo.
- `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs`: permisos de núcleo, sólo `admin`, políticas, `OfferedWith`.
- `tests/ArchitectureTests/ArchitectureTests/ArchitectureTests.csproj` (+ lock): referencias a las cuatro capas.

## 6. Pasos

Tres bloques, un implementador cada uno, en orden (el 2 y el 3 necesitan el esqueleto del 1); cada tarea es un commit. RED de
compilación con la salida del build; integración filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`). La evidencia la
escribe cada prueba nombrada con `ApiEvidence.WriteAsync("<archivo>.json", request, body, response)` en `TestResults/evidencia/`
de la raíz del worktree, al contrato `{ prueba, peticion: { metodo, ruta, cabeceras, cuerpo }, respuesta: { status, cabeceras,
cuerpo } }` del plugin, con datos de seed del harness y textos de prueba inventados (rol «Desarrollador» 120000, «Diseñador» 90000;
servicio «Desarrollo a la medida»; plantilla «Tienda en línea»). En una `[Theory]` la evidencia se escribe sólo en el caso nombrado.

**La migración es una sola.** El bloque 1 crea `InitialProjects` con `projects.roles`; los bloques 2 y 3 la regeneran
(`dotnet ef migrations remove` + `add InitialProjects`) al sumar sus tablas, para que la rama llegue a `develop` con una migración.
Después de cada regeneración se revisa que el `Up` sólo tenga `EnsureSchema`, `CreateTable` e índices.

### Bloque 1: esqueleto del módulo, permisos y roles (CA-1, CA-2, CA-3, CA-5 permisos)

**Tarea 1.1: el módulo existe y sus permisos son de núcleo, sólo de `admin`.** Primero:

- `ProjectsLayerTests` (nuevo, copia de `LoansLayerTests` con `ProjectsPermissions`, `ProjectRole`, `ProjectsInfrastructureExtensions`
  y `ProjectsEndpoints`): `DomainDoesNotReferenceOuterLayers`, `ApplicationDoesNotReferenceInfrastructureOrApi`,
  `InfrastructureDoesNotReferenceApi`, `ApplicationDoesNotReferencePersistenceLibraries`,
  `ApplicationOnlyReferencesTenancyAmongTheBusinessModules`. RED: no compila (no hay módulo).
- `CompositionRootTests.TheProjectsPermissionsAreCoreAndGoOnlyToAdmin` (**CA-5**): `[ProjectsPermissions.Read,
  ProjectsPermissions.Manage]` es `["projects.read", "projects.manage"]`; los dos están en `FactoryPermissions(provider, "admin")` y en
  ninguna de `advisor`, `billing`, `cashier`, `scheduling_manager`, `scheduling_provider`, `warehouse_supervisor`,
  `warehouse_operator`, `employee`; sus definiciones tienen categoría `"Proyectos"`, `RequiredModules` vacío y `Shape.Entity ==
  "projects.project"`.
- `CompositionRootTests.TheProjectsPermissionsHaveTheirPolicies`: `IAuthorizationPolicyProvider.GetPolicyAsync` no es `null` para los
  dos.
- `CompositionRootTests.TheCorePermissionsOfACapabilityAreOfferedOnlyWithIt`: dos `InlineData` nuevos, `("projects.read",
  "projects")` y `("projects.manage", "projects")`.

Cambio: las cuatro capas (`.csproj`, `ProjectsPermissions`, `ProjectsErrorCodes`, `ProjectsDomainException`, `ProjectsAuthorization`,
un `ProjectRole` mínimo, `ProjectsInfrastructureExtensions` vacío, `ProjectsEndpoints` sin rutas), `ProjectsRegistration`
(permisos y políticas), `AuthorizationRegistration` (admin y llamadas), `PermissionVocabulary`, `QepServiceCollectionExtensions`,
`Api.csproj`, `Bootstrapper.csproj`, `ArchitectureTests.csproj`, `Backend.slnx` y los lock files (`dotnet restore --force-evaluate`
de los proyectos tocados). Después, `EveryActionAndCategoryHasALabel`, `EveryCorePermissionOutsideThePlatformDeclaresItsCapability`,
`EveryPermissionConstantDeclaresItsModules` y `EveryRoleTemplateIsASubsetOfAdmin` siguen en verde.

**Tarea 1.2: dominio de los roles.** Primero, en `ProjectRoleCatalogTests`:

- `ReplaceCreatesRenamesChangesTheRateArchivesRestoresAndKeepsTheOrder` (**CA-1**): guardados A («Desarrollador», 100000, activo, pos
  1) y B («Diseñador», 80000, archivado, pos 2); entradas `[C nuevo («QA», 70000), B («Diseñadora UX», 85000, activo), A
  («Desarrollador senior», 120000, archivado)]` → devuelve sólo C; posiciones C=1, B=2, A=3; B restaurado con su nombre y tarifa; A
  archivado con los suyos.
- `AMissingSavedRoleIsAValidationErrorOnRoles`: sin B en las entradas → `Code == "validation.failed"` y `FieldErrors` exactamente
  `{"Roles"}`; nada cambió.
- `ANameRepeatedIgnoringCaseIsNameTakenOnTheRepeatedRow` (**CA-2**): `["Desarrollador", " desarrollador "]` →
  `"projects.role.name_taken"` con `FieldErrors` `{"Roles[1].Name"}`.
- `ARepeatedIdIsAValidationErrorOnRoles` y `MoreThanMaxRolesIsAValidationErrorOnRoles` (101 entradas).
- `AnEmptyListWithNothingSavedIsValid`: `current` vacío y entradas vacías → no lanza, devuelve vacío.

Cambio: `ProjectRole` completo, `ProjectRoleInput`, `ProjectRoleCatalog.Replace(Guid tenantId, IReadOnlyCollection<ProjectRole>
current, IReadOnlyList<ProjectRoleInput> inputs, DateTimeOffset now)`.

**Tarea 1.3: validador y handlers de roles.** Primero:

- `ReplaceProjectRolesValidatorTests.AnEmptyNameMarksItsRowWithTheContractMessage` (**CA-2**): fila 1 con `Name = "  "` → un error con
  `PropertyName == "Roles[1].Name"` y mensaje «Escribe el nombre del rol.».
- `ReplaceProjectRolesValidatorTests.ARowOutOfShapeIsAValidationErrorOnThatRow` (`[Theory]`): nombre de 81 → `Roles[0].Name`; tarifa
  `null` → `Roles[0].HourlyRate`; tarifa `-1` → `Roles[0].HourlyRate`; tarifa con tres decimales → `Roles[0].HourlyRate`; `Archived`
  `null` → `Roles[0].Archived`; id vacío → `Roles[0].Id`; `Roles` nulo → `Roles`.
- `ProjectRolesHandlerTests.WithOnlyReadTheListHasNoRate` (**CA-3**): contexto con `projects.read` → cada `HourlyRate` es `null` y
  `QuotationCount == 0`; con `projects.manage` → las tarifas guardadas.
- `ProjectRolesHandlerTests.AnotherTenantIsDeniedBeforeTouchingTheRepository`: tenant de la ruta distinto → `RequestForbiddenException`
  con `Code == "authorization.denied"` y el repositorio doble sin llamadas de lectura.
- `ProjectRolesHandlerTests.ReplacingAuditsRolesReplacedOnce`: el doble de `IProjectsAuditPublisher` recibe `projects.roles.replaced`
  con `resourceId` el tenant (la auditoría es un borde: se afirma en su doble).

Cambio: `ProjectsDtos` (roles), `ProjectRoles.cs` (`ListProjectRolesQuery`, `ReplaceProjectRolesCommand`, validador, handlers),
`ProjectsAuditActions`, puertos de roles, unidad de trabajo y auditoría, `ProjectsAuthorization.CanSeeRates`, registro en
`ProjectsRegistration.AddProjectsModule`.

**Tarea 1.4: persistencia y rutas de roles.** Primero, con `ProjectsApiHarness` (base migrada, tenant sembrado con todos los
módulos, `Seed:Enabled=false`):

- `ProjectRolesApiTests.PutRolesCreatesRenamesArchivesRestoresAndKeepsTheOrder` (**CA-1**): `PUT /roles` con A y B nuevos → 200 con
  `[A, B]`, ids de la pantalla y tarifas; segundo `PUT` `[B renombrado y con otra tarifa, A archivado, C nuevo]` → 200 en ese orden;
  tercer `PUT` con A restaurado; `GET /roles` relee cada estado igual; `audit.entries` tiene tres `projects.roles.replaced`. Evidencia
  (el segundo `PUT`): `projects_roles_put_saved.json`.
- `ProjectRolesApiTests.AnEmptyNameIs422WithTheRowKey` (**CA-2**): fila 1 sin nombre → 422 `validation.failed`,
  `errors["roles[1].name"] == ["Escribe el nombre del rol."]`. Evidencia: `projects_roles_name_required.json`.
- `ProjectRolesApiTests.ARepeatedNameIgnoringCaseIs422NameTaken` (**CA-2**): «Desarrollador» y «DESARROLLADOR» → 422
  `projects.role.name_taken`, `errors["roles[1].name"]`; el `GET` sigue con lo anterior. Evidencia: `projects_roles_name_taken.json`.
- `ProjectRolesApiTests.ASavedRoleMissingFromTheBodyIs422OnRoles`: guardados A y B, `PUT` sólo con A → 422 `validation.failed`,
  `errors["roles"]`; B sigue. Evidencia: `projects_roles_missing_saved_role.json`.
- `ProjectRolesApiTests.AnIdOfAnotherTenantsRoleIs422OnRoles`: la otra empresa guardó un rol con id X; `PUT` de esta empresa con id X
  como nuevo → 422 `validation.failed`, `errors["roles"]` (la traducción de `PK_roles`).
- `ProjectRolesApiTests.WithOnlyReadTheRolesHaveNoRate` (**CA-3**): cliente con sólo `projects.read` → 200 y todo `hourlyRate` es
  `null`, `quotationCount` 0; `PUT /roles` con sólo `projects.read` → 403. Evidencia (el `GET`):
  `projects_roles_read_without_rate.json`.

Cambio: `ProjectsDbContext` (roles y proyección de auditoría), `ProjectsDbContextFactory`, `ProjectRoleRepository`,
`ProjectsUnitOfWork` (concurrencia y `PK_roles`), `ProjectsAuditPublisher`, `ProjectsDatabaseInitializer`, migración
`InitialProjects` (sólo `projects.roles`), `ProjectsEndpoints` (`GET`/`PUT /roles`), `Program.cs` (mapeo e inicialización después de
Loans), `ProjectsInfrastructureExtensions` y `ProjectsTenantDataPurger` con `roles` (para que `TenantDeletionCoverageTests` no se
ponga rojo en este bloque).

**Tarea 1.5: acceso.** Primero, en `ProjectsAccessApiTests`:

- `AnotherTenantInTheRouteIs403Never404` (**CA-3**): ruta con el tenant de la otra empresa y permisos `projects.*` → 403
  `authorization.denied` en `GET /roles` y en `PUT /roles`. Evidencia (el `GET`): `projects_roles_other_tenant_forbidden.json`.
- `WithTheModuleOffEveryRouteIs403ModuleNotEnabled`: tenant sembrado sin `projects` → `GET /roles` responde 403
  `tenancy.module_not_enabled` (y `PUT /roles` igual). Evidencia: `projects_module_not_enabled.json`.
- `WithoutAnyProjectsPermissionTheRolesAre403`: sin `projects.read` → 403.

Cambio: ninguno si 1.3 y 1.4 están completos.

Al cerrar el bloque: `ArchitectureTests` completo, unitarias de Projects, clases `ProjectRolesApiTests` y `ProjectsAccessApiTests`, y
`TenantDeletionCoverageTests` (Tenancy.IntegrationTests, filtrada por nombre).

### Bloque 2: tipos de servicio (CA-4)

**Tarea 2.1: dominio del tipo de servicio.** Primero, en `ServiceTypeTests`:

- `MarkingAndUnmarkingDefaultBumpsTheVersion`: `MarkDefault` → `IsDefault`, `Version` +1; `UnmarkDefault` → `false`, +1.
- `ArchivingADefaultUnmarksIt`: default archivado → `IsArchived`, `!IsDefault`.
- `AnArchivedTypeCannotBeMarkedDefault`: `MarkDefault` sobre archivado → `ProjectsDomainException` `validation.failed` con
  `FieldErrors` `{"IsDefault"}`.
- `RestoreBringsItBackWithoutDefault`: archivado → `Restore` → activo y no default.
- `TheSnapshotFitsTheVariantNameTo200`: nombre de 250 → 200 con «…».

Cambio: `ServiceType`, `ServiceVariantSnapshot`.

**Tarea 2.2: handlers, resolución de la variante y composición.** Primero, en `ServiceTypeHandlerTests` (dobles de
`IProjectsCatalogLookup`, `IProjectsSiigoCodes`, `ITenantModules` y repositorios):

- `AVariantThatIsNotAnActiveServiceIsVariantInvalid` (**CA-4**, `[Theory]`): no existe; `IsService == false`; `IsActive == false` →
  `"projects.service_type.variant_invalid"` con `FieldErrors` `{"VariantId"}` y nada guardado.
- `MarkingANewDefaultUnmarksThePreviousOne` (**CA-4**): default actual X; crear Y con `isDefault: true` → X `!IsDefault`, Y
  `IsDefault`, dentro de una transacción confirmada una vez.
- `UpdatingWithoutChangingTheVariantDoesNotRevalidateIt`: tipo cuya variante ya no está activa; `PUT` con el mismo `variantId` y otro
  nombre → se guarda; con otro `variantId` inactivo → `variant_invalid`.
- `TheDtoTakesNameCodeAndTaxFromTheCatalogAndFallsBackToTheSnapshot`: variante presente → nombre, código, `taxPercentage` 19 y
  `taxKind` `"IVA"` del catálogo, `variantAvailable: true`; variante ausente → nombre y código de la foto, IVA `null`,
  `variantAvailable: false`.
- `SiigoCodeIsNullWithTheSiigoModuleOffAndWithoutLink`: con `siigo` apagado el doble de `IProjectsSiigoCodes` no se consulta y
  `siigoCode` es `null`; con `siigo` prendido y vínculo, el código; prendido sin vínculo, `null`.
- `ArchivingTwiceDoesNotAuditTwice`.

Cambio: `ProjectsVariantFacts`, `IProjectsCatalogLookup`, `IProjectsSiigoCodes`, `IServiceTypeRepository`, `ServiceTypes.cs`
(comandos, consultas, `ServiceTypeWriteValidator`, `ServiceVariantResolver`, `ServiceTypeComposer`, handlers), DTO y registro.

**Tarea 2.3: persistencia, adaptadores y rutas.** Primero, en `ServiceTypesApiTests` (el harness siembra con `catalog.product.manage`
un servicio activo con tasa «IVA 19 %», un producto físico y un servicio desactivado, por `POST /catalog/products`):

- `CreatingAServiceTypeReturnsTheCatalogFacts`: `POST /service-types` `{ name: "Desarrollo", variantId, isDefault: false }` → 201
  con `productId`, `variantName`, `variantCode`, `taxPercentage: 19`, `taxKind: "IVA"`, `siigoCode: null`, `variantAvailable: true`,
  `archived: false`; una fila `projects.service_type.created` en `audit.entries`. Evidencia: `projects_service_type_created.json`.
- `MarkingADefaultUnmarksThePreviousOne` (**CA-4**): A default; `PUT /service-types/{B}` con `isDefault: true` → 200 con B default;
  el `GET` trae A sin default. Evidencia (el `PUT`): `projects_service_type_default_moved.json`.
- `AVariantThatIsNotAnActiveServiceIs422VariantInvalid` (**CA-4**, `[Theory]`): la variante del producto físico; la del servicio
  desactivado; un id inventado → 422 `projects.service_type.variant_invalid`, `errors["variantId"]`. Evidencia (el físico):
  `projects_service_type_variant_invalid.json`.
- `ARepeatedNameIgnoringCaseIs422NameTaken`: «Desarrollo» y luego «DESARROLLO» (también contra uno archivado) → 422
  `projects.service_type.name_taken`, `errors["name"]` (la traducción de `IX_service_types_tenant_normalized_name`). Evidencia:
  `projects_service_type_name_taken.json`.
- `ArchiveAndRestore`: `POST /archive` sobre el default → 200 `archived: true`, `isDefault: false`; `POST /restore` → `archived:
  false`; `PUT` con `isDefault: true` sobre uno archivado → 422 `validation.failed` `errors["isDefault"]`; un id inexistente en el
  tenant → 404 `projects.service_type.not_found`. Evidencia (el archivar): `projects_service_type_archived.json`.
- `ADeactivatedVariantShowsAsUnavailable`: se desactiva el servicio en el catálogo después de crear el tipo → el `GET` lo trae con
  `variantAvailable: false` y los datos de la foto.
- `WithOnlyReadTheServiceTypesAreListedAndWritesAre403`: `GET` 200 con `projects.read`; `POST` 403.

Cambio: `ProjectsDbContext` (`service_types`, `normalized_name`, los dos índices únicos, `version`), `ServiceTypeRepository`,
`ProjectsUnitOfWork` (los dos índices nuevos y la transacción), `ProjectsCatalogLookup`, `ProjectsSiigoCodes`,
`ProjectsRegistration.AddProjectsModuleAdapters`, rutas de `/service-types`, `ProjectsTenantDataPurger` con `service_types`, y
regenerar `InitialProjects`.

**Tarea 2.4: el código de Siigo contra el esquema migrado.** Primero
`ServiceTypesApiTests.TheSiigoCodeComesFromTheMostRecentVariantLinkWithTheSiigoModuleOn`: tenant con `siigo` prendido; se insertan por
SQL dos filas de `siigo.settings` (dos conexiones) y dos de `siigo.variant_links` para la variante con códigos `SRV-OLD` (`linked_at`
de ayer) y `SRV-NEW` (hoy) → el `GET /service-types` trae `siigoCode: "SRV-NEW"`; con `siigo` apagado (`tenancy.tenant_modules` sin
la fila) → `null`. Es la prueba que amarra el SQL crudo de `ProjectsSiigoCodes` al esquema real. Evidencia (con el módulo prendido):
`projects_service_type_siigo_code.json`.

Cambio: ninguno si 2.3 está completo; entrada nueva en `.claude/rules/sql-entre-modulos.md` que nombra tabla, columnas y esta prueba.

Al cerrar el bloque: `ArchitectureTests`, unitarias de Projects, clases `ServiceTypesApiTests`, `ProjectRolesApiTests` y
`ProjectsAccessApiTests`, y `TenantDeletionCoverageTests`.

### Bloque 3: plantillas de alcance, purga completa y documentación (CA-5)

**Tarea 3.1: dominio del contenido.** Primero, en `ScopeTemplateTests`:

- `CountsPhasesAndItemsIncludingLooseOnes`: dos fases con 2 y 3 ítems y 1 suelto → `PhaseCount == 2`, `ItemCount == 6`.
- `TwoContentsWithTheSameListsAreEqual`: dos contenidos armados por separado con las mismas fases, ítems y estimaciones son iguales
  (el comparador de EF depende de esto).
- `ContentRoundTripsThroughJsonUnchanged`: serializar y deserializar con las opciones del `DbContext` da un contenido igual.

Cambio: `ScopeEstimate`, `ScopeItem`, `ScopePhase`, `ScopeTemplateContent`, `ScopeTemplateLimits`, `ScopeTemplate`.

**Tarea 3.2: validador y roles conocidos.** Primero, en `ScopeTemplateValidatorTests`:

- `AFieldOutOfShapeIsAValidationErrorOnItsPath` (`[Theory]`): nombre vacío → `Name`; nombre de 121 → `Name`; 31 fases →
  `Content.Phases`; 301 ítems en total → `Content`; fase sin nombre → `Content.Phases[0].Name`; `Optional` nulo →
  `Content.Phases[0].Optional`; ítem sin texto → `Content.Phases[0].Items[0].Text`; ítem suelto de 2001 → `Content.Items[0].Text`;
  horas 0 → `Content.Items[0].Estimates[0].Hours`; horas 10000,5 → la misma; un `roleId` repetido en el ítem →
  `Content.Items[0].Estimates[1].RoleId`; supuestos de 4001 → `Content.Assumptions`.
- `AnUnknownRoleIsAValidationErrorOnItsEstimate` (`ScopeTemplateRoles`, rol doble): un `roleId` que no está en los roles del tenant →
  `ValidationException` con `Content.Phases[0].Items[1].Estimates[0].RoleId`; un rol archivado → válido.

Cambio: `ScopeTemplateWriteValidator`, `ScopeTemplateRoles.EnsureKnownAsync`, DTO de plantillas.

**Tarea 3.3: handlers, persistencia y rutas de plantillas.** Primero, en `ScopeTemplatesApiTests` (roles «Desarrollador» y
«Diseñador» guardados por `PUT /roles`):

- `CreatingATemplateReturnsItWithItsContent`: `POST /scope-templates` con dos fases (una `optional`), ítems con `detail` y
  estimaciones por rol, un ítem suelto, supuestos y exclusiones → 201 con el mismo contenido; `GET /scope-templates/{id}` lo relee
  igual; una fila `projects.scope_template.created`. Evidencia: `projects_scope_template_created.json`.
- `TheListCarriesPhaseAndItemCountsAndNoPrices`: `GET /scope-templates` con `projects.read` → `[{ id, name, phaseCount: 2,
  itemCount: 4 }]`, y ningún nombre de propiedad del cuerpo (lista y detalle) contiene `price`, `rate` ni `amount`. Evidencia:
  `projects_scope_template_list.json`.
- `AnInvalidTemplateIs422WithItsPath`: horas 0 → 422 `validation.failed`, `errors["content.phases[0].items[0].estimates[0].hours"]`;
  rol desconocido → `errors["content.phases[0].items[0].estimates[0].roleId"]`. Evidencia (horas):
  `projects_scope_template_invalid.json`.
- `UpdatingReplacesTheWholeTemplate`: `PUT` con otro nombre y una fase menos → 200; el `GET` trae sólo lo nuevo.
- `DeletingRemovesTheTemplate`: `DELETE` → 204; el `GET` siguiente → 404 `projects.scope_template.not_found`; una fila
  `projects.scope_template.deleted`. Evidencia (el `DELETE`): `projects_scope_template_deleted.json`.
- `WithOnlyReadTemplatesAreReadableAndWritesAre403`.

Cambio: `IScopeTemplateRepository`, `ScopeTemplates.cs` (consultas, comandos y handlers), `ProjectsDbContext` (`scope_templates` con
`jsonb`), `ScopeTemplateRepository`, rutas de `/scope-templates`, `ProjectsTenantDataPurger` con `scope_templates`, registro, y
regenerar `InitialProjects`.

**Tarea 3.4: purga de la empresa.** Primero `ProjectsTenantDataPurgerTests.ThePurgeLeavesNoProjectsRowOfTheTenantAndKeepsTheOther`
(**CA-5**): dos empresas, cada una con dos roles, un tipo de servicio y una plantilla sembrados por la API;
`TenantDataPurgerRows.OfAsync` antes da filas en las tres tablas (con el `Assert.All(before, row > 0)` de Loans); `PurgeAsync` de la
primera → sus tres tablas en 0, la otra empresa igual que antes; `Tables` declara exactamente `projects.roles`,
`projects.service_types` y `projects.scope_templates`.

Cambio: ninguno si las tareas anteriores sumaron cada tabla al purgador; si no, completarlo.

**Tarea 3.5: documentación del módulo.** Sin prueba nueva (documentación): `README.md` gana la sección del módulo (esquema
`projects`, rutas, permisos de núcleo con `OfferedWith`, migración `InitialProjects`, `quotationCount` en 0 hasta la rebanada 2, y
`siigoCode` desde `siigo.variant_links`) y `projects` en la lista de claves de módulo (línea 1018). Commit `docs(projects):`.

Al cerrar el bloque: `ArchitectureTests` completo, unitarias de Projects, el proyecto `Modules.Projects.IntegrationTests` completo,
`TenantDeletionCoverageTests` y la revisión del `Up` de `InitialProjects` (sólo `EnsureSchema`, tres `CreateTable` e índices).

Cobertura: CA-1 → 1.2/1.4; CA-2 → 1.2/1.3/1.4; CA-3 → 1.3/1.4/1.5; CA-4 → 2.2/2.3; CA-5 → 1.1 (permisos) y 3.4 (purga). Contrato sin
criterio: módulo apagado → 1.5; archivar/restaurar → 2.3; `siigoCode` → 2.2/2.4; plantillas → 3.1-3.3.

Evidencia esperada (17; `projects_scope_template_deleted.json` es un 204 sin cuerpo de respuesta y cuenta igual):
`projects_roles_put_saved.json`, `projects_roles_name_required.json`, `projects_roles_name_taken.json`,
`projects_roles_missing_saved_role.json`, `projects_roles_read_without_rate.json`, `projects_roles_other_tenant_forbidden.json`,
`projects_module_not_enabled.json`, `projects_service_type_created.json`, `projects_service_type_default_moved.json`,
`projects_service_type_variant_invalid.json`, `projects_service_type_name_taken.json`, `projects_service_type_archived.json`,
`projects_service_type_siigo_code.json`, `projects_scope_template_created.json`, `projects_scope_template_list.json`,
`projects_scope_template_invalid.json`, `projects_scope_template_deleted.json`.

## 7. Atajos prohibidos

- Permisos con `RequiredModules: [Projects]` (el 403 con el módulo apagado saldría sin `tenancy.module_not_enabled`), o permisos sin
  `OfferedWith`.
- Un permiso sin su política en `AddProjectsModulePolicies`, o un handler registrado por escaneo en vez de a mano.
- Saltarse `ProjectsAuthorization` en un handler porque la ruta ya tiene política, o devolver 404 a otra empresa.
- Mandar la tarifa y que la pantalla la esconda: sin `projects.manage`, `hourlyRate` sale `null` del backend.
- Copiar el IVA o el código de Siigo en el tipo de servicio, o aceptarlos en el cuerpo.
- Referenciar `Modules.Catalog.*`, `Modules.Siigo.*` o `Modules.Quotations.*` desde `Projects.Application`; leer Siigo de otra forma que
  el adaptador de Bootstrapper.
- Validar sólo en el dominio o sólo en el validador: el validador da el campo, el dominio la regla (`ProjectRoleCatalog`,
  `ServiceType`).
- Armar un 422 o un 412 a mano en el handler o el endpoint, o capturar `PostgresException` en Application.
- Traducir `23505` sin mirar el nombre del índice.
- Borrar el rol que no viene en el `PUT` (se responde `validation.failed`; archivar es explícito).
- Un índice único sobre el nombre del rol (rompe el intercambio de nombres en un guardado).
- Una plantilla con algún precio, tarifa o total.
- Olvidar una tabla en `ProjectsTenantDataPurger`, o sumarla a `TenantDeletionPendingData` en vez del purgador.
- Un `Up` con `UPDATE`, `DELETE` o `DROP`, o dejar en la rama más de una migración del módulo.
- Escribir la auditoría con `IAuditRecorder` (acumula en `TenancyDbContext`, que esta unidad de trabajo no guarda: la fila se pierde
  sin error).
- Pruebas que sólo miran el status HTTP de una escritura sin afirmar lo guardado y la auditoría.
- Dobles de clases propias en las pruebas de integración (el catálogo y Siigo se siembran de verdad); en las unitarias sólo se doblan
  los puertos del módulo, como en las pruebas vecinas.
- Evidencia tomada a mano.
- Datos reales en un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- La partición de `ServiceTypes.cs`, `ScopeTemplates.cs` y `ProjectRoles.cs` en más archivos si alguno crece demasiado, sin cambiar los
  nombres públicos.
- Los textos de los mensajes (en español, tuteando, sin el valor enviado), salvo «Escribe el nombre del rol.», que es del contrato.
- Cómo arma cada prueba el `HttpRequestMessage` para `ApiEvidence` y qué columnas mínimas llena el `INSERT` de `siigo.settings` en la
  tarea 2.4 (las que la tabla exija como `NOT NULL`).
- Si `ProjectsApiHarness` usa un host por prueba (como `LoansApiHarness`) o uno por clase, respetando la regla de hosts compartidos de
  `.claude/rules/pruebas-y-entorno-local.md`.
- El generador del id de un tipo de servicio y de una plantilla (`Guid.CreateVersion7()` como `SalesPipeline`, o `Guid.NewGuid()`).
- **Decisiones tomadas en este spec** (el contrato no las fija; se implementan así y se nombran en el comentario de cierre, sin
  bloquear; ninguna es de producto ni pide al owner):
  1. `taxKind` es el `Type` de la tasa del producto (`"IVA"` con los tipos de hoy), y `taxPercentage` su `VatPercentage`; los dos
     `null` sin tasa, con una tasa borrada o con la variante ausente.
  2. `siigoCode`: con varias conexiones de Siigo, gana el vínculo más reciente (`linked_at`); `null` con el módulo apagado o sin
     vínculo.
  3. Topes no dichos por el contrato: 100 roles; tarifa de 0 a 999.999.999.999,99 con dos decimales; fase de 1 a 200; texto de ítem
     de 1 a 2000; detalle hasta 4000; supuestos y exclusiones como texto hasta 4000 cada uno; horas mayores que 0 y hasta 10000 con dos
     decimales; un rol a lo sumo una vez por ítem.
  4. `assumptions` y `exclusions` son texto (no listas).
  5. Archivar un tipo por defecto lo desmarca; restaurarlo no lo vuelve a marcar; marcar por defecto uno archivado es
     `validation.failed` en `isDefault`.
  6. El nombre de un tipo es único entre activos y archivados del tenant; las plantillas no tienen nombre único (el contrato no da
     código).
  7. La variante de un tipo se revalida sólo si cambia; la foto de nombre y código pinta el tipo cuando la variante ya no existe.
  8. Códigos fuera del contrato: 404 `projects.service_type.not_found` y `projects.scope_template.not_found` (id inexistente dentro
     del tenant); 412 `concurrency.conflict` cuando dos «por defecto» o dos ediciones chocan; 422 `validation.failed` en `roles` cuando
     el id de un rol nuevo ya es de otra empresa; `name_taken` de rol y de tipo llevan además su campo en `errors`.
  9. Orden de las listas: roles en el orden guardado; tipos y plantillas por nombre, archivados incluidos.
  10. Un `roleId` de una estimación debe ser un rol del tenant (archivado vale); los roles nunca se borran, así que una plantilla no
      queda con un rol colgando.
  11. Acciones de auditoría: `projects.roles.replaced`, `projects.service_type.created|updated|archived|restored`,
      `projects.scope_template.created|updated|deleted`.
- Notas para el cierre (comentario de cierre y handoff): la única desviación es la clave camelCase de `errors` (`roles[1].name`); los
  permisos `projects.read|manage` tienen dos segmentos como dice el contrato (la convención es `módulo.recurso.acción`; precedente de
  dos segmentos: `advisorship.*` en `TenancyPermissions`); la pantalla elige la variante con `GET /catalog/products?kind=Service`, que
  exige `catalog.product.read`; los términos nuevos van a `docs/glosario.md` en el commit `docs:` del cierre en `develop`; el `Up` de
  `InitialProjects` sólo crea (se informa al owner antes del merge).
