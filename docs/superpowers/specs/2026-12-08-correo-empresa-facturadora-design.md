# Exigir el correo de la empresa facturadora al invitar y editar un distribuidor

Tarjeta: <https://trello.com/c/j5QileVL> — `[backend] Mayorista: exigir el correo de la empresa facturadora al invitar y
editar un distribuidor`. Rama: `feature/correo-empresa-facturadora`. Rebanada 1 de 1. Habilita <https://trello.com/c/P3xZ7hsI>.

## 1. Qué y por qué

Copia del pedido (tarjeta): la empresa facturadora de un distribuidor debe tener correo: se copia al proveedor vinculado al
aceptar (`WholesaleSupplierLinker.EnsureLinkedSupplierAsync`, `Email: company.Email`), y sin él el distribuidor no puede enviar
órdenes por correo (`purchases.order.supplier_email_missing`). Si la empresa no lo tiene, la invitación (o el cambio de empresa)
lo recibe y lo guarda en la empresa.

Contrato aprobado por el owner (2026-12-08, <https://trello.com/c/RT5lrJvm>), copiado de la tarjeta:

- Rutas: `GET /api/v1/tenants/{tenantId}/wholesale/distributors/options` (cambia: `companies[].hasEmail`).
  `POST …/wholesale/distributors` y `PUT …/wholesale/distributors/{id}` (cambian: `billingCompanyEmail`). Permiso
  `wholesale.distributor.manage`, igual que hoy.
- Campos: `companies[].hasEmail: boolean`. `billingCompanyEmail: string | null`, opcional; sólo llena un correo vacío; si la
  empresa ya tiene correo se ignora. En el `PUT` la regla aplica sólo si cambia `billingCompanyId`.
- Errores: `422 wholesale.distributor.company_email_required`. `403 wholesale.distributor.company_email_forbidden` (llega
  `billingCompanyEmail` para una empresa sin correo sin `companies.company.manage`). `422 validation.failed` en
  `BillingCompanyEmail` (formato inválido).
- Lo que no cambia: reenviar y aceptar invitaciones, permisos, y el correo sigue opcional en Empresas. Si la invitación falla,
  la empresa no cambia.

Criterios de aceptación (de la tarjeta):

1. Invitar con una empresa sin correo y sin `billingCompanyEmail` responde `422 wholesale.distributor.company_email_required`.
2. Con el correo, se crea la invitación y la empresa queda con ese correo; si la invitación falla, la empresa no cambia.
3. Una empresa con correo nunca se sobrescribe.
4. Sin `companies.company.manage`, mandar el correo para una empresa sin correo responde
   `403 wholesale.distributor.company_email_forbidden`.
5. `PUT` que cambia a una empresa sin correo exige lo mismo; `PUT` sin cambiar de empresa no pide correo.
6. `GET …/options` trae `hasEmail` por empresa.

Fuera de esta rebanada: rellenar distribuidores que ya aceptaron.

Prototipo: no aplica (la tarjeta no trae línea Prototipo).
Necesidad: <https://trello.com/c/RT5lrJvm>

Términos: ninguno. No hay `docs/glosario.md`: se nombra como el código (`BillingCompany`, `Company.Email`).

## 2. Diseño

### Qué hay hoy (verificado en el código)

- `DistributorTerms.EnsureValidAsync` (`InviteDistributor.cs:162`) busca la empresa por `IWholesaleCompanyLookup.FindAsync` y
  exige `IsActive && Eligible` (`422 wholesale.distributor.company_invalid`). No mira el correo, aunque `WholesaleCompanyRef`
  ya lo trae (`Ports.cs:309`, campo `Email`).
- `InviteDistributorHandler` y `UpdateDistributorHandler` guardan con un solo `IWholesaleUnitOfWork.SaveChangesAsync`, sin
  transacción explícita, y después componen el detalle (`DistributorComposer.DetailAsync`, que lee la empresa por
  `IWholesaleCompanyLookup`).
- Empresas: `Company.Email` es opcional (`CompanyWriteRules`, `Company.Update` reemplaza el recurso entero). La única escritura
  de Companies hecha por el sistema es `ICompanyProvisioning` (`CompanyProvisioning.cs`), sin permiso ni `IExecutionContext`.
  Companies audita por outbox (`CompaniesAuditPublisher`, `platform.audit.recorded.v1` en `platform.outbox_messages`, mapeada por `CompaniesDbContext`) y **no publica
  eventos de integración** al cambiar una empresa: el único evento del outbox es la auditoría.
- `CompanyRepository.FindAsync` carga **con tracking**; `Company` tiene `Version` como token de concurrencia y
  `CompaniesUnitOfWork` traduce `DbUpdateConcurrencyException` a `412 concurrency.conflict`.

### El punto delicado: dos unidades de trabajo, un solo resultado

El contrato exige que si la invitación falla la empresa no cambie. La empresa vive en `CompaniesDbContext` y la invitación en
`WholesaleDbContext`. El repo ya resuelve esta forma exacta: **el adaptador de Bootstrapper enrola el `DbContext` del otro
módulo en la conexión y la transacción del módulo que manda** (`WholesaleSupplierLinker.UnlinkSupplierAsync`, spec 2026-12-07;
también `SiigoCredentialChangeGuard`, `CompanyDefaultTaxRates`, `PurchasesCatalogWriter`, `ShopifyCatalogWriter`). El servicio
del otro módulo guarda con su propia unidad de trabajo y su auditoría va en su outbox, todo dentro de la transacción ajena: o
confirman juntos o ninguno. Es el patrón que se usa acá.

Restricción documentada del patrón (`WholesaleSupplierLinker`, `CompanyDefaultTaxRates`): después del commit el `DbContext`
enrolado apunta a una transacción terminada y **nada más en el scope debe usarlo**. Como `DistributorComposer.DetailAsync` lee
la empresa por `CompaniesDbContext`, el detalle se compone **dentro de la transacción, después del `SaveChangesAsync` y antes
del `CommitAsync`**. Es sólo lectura; dentro de la transacción ve el correo recién escrito.

### Piezas

| Pieza | Capa / módulo | Patrón (nombre del repo) |
| --- | --- | --- |
| `Company.FillMissingEmail(string email, DateTimeOffset occurredAt): bool` | `Modules.Companies.Domain` | Método de agregado: `EnsureActive()`, normaliza con `CompanyContactInfo.Normalized()` (mismo `email_invalid`/`email_too_long`), sólo escribe si `Email` es `null`; sube `Version` y `UpdatedAt`; devuelve si cambió (como `SetWithholdingTaxRates`). |
| `ICompanyEmailCompletion` + `CompanyEmailCompletion` | `Modules.Companies.Application` | Servicio de escritura del sistema, calcado de `ICompanyProvisioning`: sin permiso ni `IExecutionContext` (la autorización la hace quien llama), actor explícito. Busca con `ICompanyRepository.FindAsync` (404 `companies.company.not_found` si no está), llama `FillMissingEmail`, y si cambió audita `companies.company.updated` por `ICompaniesAuditPublisher` y guarda con `ICompaniesUnitOfWork`. Se registra en `CompaniesInfrastructureExtensions` junto a `ICompanyProvisioning`. |
| `IWholesaleBillingCompanyEmail` | `Modules.Wholesale.Application` (`Ports.cs`) | Puerto hacia Companies, como `IWholesaleSupplierLinker`. Doc: «corre dentro de la transacción abierta del módulo y confirma o se revierte con ella». |
| `WholesaleBillingCompanyEmail` | `Bootstrapper` | Adaptador calcado de `WholesaleSupplierLinker.UnlinkSupplierAsync`: exige `wholesale.Database.CurrentTransaction` (si no, `InvalidOperationException`), `companies.Database.SetDbConnection(..., contextOwnsConnection: false)` y `UseTransactionAsync`, luego `ICompanyEmailCompletion.FillMissingEmailAsync`. Registro junto a `IWholesaleSupplierLinker` en `QepServiceCollectionExtensions`. |
| `WholesalePermissions.CompanyManage = "companies.company.manage"` | `Modules.Wholesale.Application` | Literal repetido porque Mayorista no referencia Companies, como `WholesalePermissions.PriceListManage`; lo amarra una prueba de `CompositionRootTests` (como `ThePriceListPermissionIsCatalogsAndGoesToAdminOnly`). No es un permiso nuevo: no hay definición ni política que agregar (las de Companies ya existen) y la ruta no lo exige: lo consulta el handler con `executionContext.HasPermission`. |
| `WholesaleErrorCodes.DistributorCompanyEmailRequired` / `.DistributorCompanyEmailForbidden` y `WholesaleConflicts.CompanyEmailRequired()` (`WholesaleDomainException` → 422) / `CompanyEmailForbidden()` (`RequestForbiddenException` → 403) | `Modules.Wholesale.Domain` / `Application` | Códigos por tipo; status del mapeo central de `ApiExceptionHandler` (ningún status a mano). |
| `DistributorTerms.EnsureValidAsync` devuelve el `WholesaleCompanyRef`; nuevo `DistributorTerms.BillingCompanyEmailToFill(IExecutionContext, WholesaleCompanyRef, string?) : string?` | `Modules.Wholesale.Application` (`InviteDistributor.cs`) | Las verificaciones que repiten invitar y editar ya viven ahí. Empresa con correo → `null` (se ignora lo que llegue). Sin correo y sin `billingCompanyEmail` (o en blanco) → 422 `company_email_required`. Sin correo, con correo y sin `CompanyManage` → 403 `company_email_forbidden`. Si no, el correo recortado. |
| `BillingCompanyEmail` en `InviteDistributorCommand`, `UpdateDistributorCommand`, `DistributorInviteRequest`, `DistributorUpdateRequest` | Application / Api | Último parámetro opcional `string? BillingCompanyEmail = null`. |
| Regla de `BillingCompanyEmail` en `InviteDistributorValidator` y `UpdateDistributorValidator` | Application (`DistributorWriteRules.cs`) | FluentValidation → `422 validation.failed` con `errors["BillingCompanyEmail"]`. Sólo si no está en blanco: a lo sumo `DistributorTextLimits.Email` (254, igual a `CompanyContactInfo.EmailMaxLength`) recortado y la forma de `DistributorProfileValidator.IsEmail` (pasa a `internal static` y se reutiliza, no se copia). |
| `DistributorCompanyOptionDto.HasEmail` | Application (`DistributorDtos.cs`) | BFF: el formulario decide si pide el correo sin conocer el correo ni esperar el 422; el motivo se escribe en el `<summary>` del DTO. |

### Orden en los handlers

`InviteDistributorHandler`: 403 → 422 validación → 404 lista → 422 asesor → 422 empresa → **422 `company_email_required` /
403 `company_email_forbidden`** → 422 ciudad → 409 documento → 422 `Phone` → 422 conexión → `BeginTransactionAsync` →
(si hay correo que llenar) `IWholesaleBillingCompanyEmail.FillMissingAsync` → `Distributor.Invite`, auditoría, eventos →
`SaveChangesAsync` → `composer.DetailAsync` → `CommitAsync`. La transacción se abre siempre (un solo camino, como
`DeleteDistributorHandler` con una invitada). Todo lo que rechaza va antes de abrirla: la empresa sólo se toca cuando ya no
queda validación; si falla el guardado de Wholesale (p. ej. la carrera del índice `DistributorIdentificationIndex` → 409) el
`Dispose` sin commit revierte también la empresa.

`UpdateDistributorHandler`: igual, con la verificación del correo sólo si `command.BillingCompanyId !=
distributor.BillingCompanyId`, justo después de `DistributorTerms.EnsureValidAsync`. Sin cambio de empresa, `billingCompanyEmail`
se ignora y no se consulta el permiso. La transacción envuelve `ChangeProfile`/`ChangeNoticeTarget`/`ChangeTerms`, auditoría,
guardado y composición.

La auditoría de Wholesale (`wholesale.distributor.invited` / `.updated`) no cambia: el cambio de la empresa lo audita Companies
(`companies.company.updated`) en su outbox, dentro de la misma transacción.

### Concurrencia

«Una empresa con correo nunca se sobrescribe» se cumple aunque otra sesión le ponga correo entre la lectura y la escritura:
`FindAsync` de la empresa queda rastreado desde `EnsureValidAsync` (mismo `CompaniesDbContext` del scope), el `UPDATE` lleva la
`Version` leída y pierde con `412 concurrency.conflict` (`CompaniesUnitOfWork`), que revierte la transacción entera.

### Referencias entre módulos y ArchitectureTests

- Sin referencia nueva entre módulos: `Modules.Wholesale.Application` sigue sin ver Companies (el permiso es un literal);
  Bootstrapper ya referencia `Modules.Companies.Application` y `Modules.Companies.Infrastructure` (`Bootstrapper.csproj:17`).
  `WholesaleLayerTests.ApplicationOnlyReferencesTenancyAmongTheBusinessModules` y `CompaniesLayerTests` siguen en verde sin
  tocarlas.
- Se **agrega** una prueba a `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` (el literal del permiso):
  dispara el aviso «Requiere autorización del owner» de `test-feature.ps1`; no frena el merge y se nombra en el comentario de
  cierre (regla «Specs, planes y contratos no piden aprobación»).
- Sin migración: no hay columnas nuevas.

### Contrato (sin desvío)

- `GET …/wholesale/distributors/options`: cada `companies[]` suma `hasEmail` (`true` si `Company.Email` no está vacío).
- `POST …/wholesale/distributors` y `PUT …/wholesale/distributors/{id}`: cuerpo suma `billingCompanyEmail?: string | null`.
- Errores nuevos: `422 wholesale.distributor.company_email_required`, `403 wholesale.distributor.company_email_forbidden`,
  `422 validation.failed` con `errors.BillingCompanyEmail`.
- Detalle conocido del orden: un `billingCompanyEmail` mal formado responde 422 `validation.failed` aunque la empresa ya tenga
  correo, porque el validador corre antes de mirar la empresa (como todo el cuerpo). Un correo que la regla deja pasar pero
  `CompanyContactInfo` rechaza sale tal cual como `422 companies.company.email_invalid` (precedente: «lo que Companies rechaza
  sale tal cual», `.claude/rules/mayorista-compras.md`).

### Alternativas descartadas

- **Camino corto: llamar `ICompanyProvisioning`/un `UpdateCompany` aparte, antes o después del `SaveChanges` de Wholesale.**
  Dos commits: si el segundo falla, una empresa cambia sin invitación (o al revés). Rompe «si la invitación falla, la empresa
  no cambia».
- **Mandar `UpdateCompanyCommand` por el dispatcher.** Exige reenviar el recurso entero (el `PUT` de Companies borra lo que no
  viene), corre su propio permiso y su siembra de tasas después del commit; y no comparte transacción.
- **Outbox de Wholesale con un consumidor en Companies.** Consistencia eventual: la invitación sale (y el correo al
  distribuidor) antes de que la empresa tenga correo; además no hay inbox de Companies y sería una pieza nueva.
- **`UPDATE companies.companies` con SQL crudo desde el adaptador.** Se salta el agregado (normalización, `EnsureActive`,
  `Version`) y la auditoría de Companies; `sql-entre-modulos` es para lecturas/escrituras que no tienen servicio, y éste se
  puede tener.
- **Escribir el correo en `IWholesaleCompanyLookup`.** Es un puerto de lectura; mezclarlo deja un lookup que exige transacción.
- **Exigir `companies.company.manage` en la política de la ruta.** Cambiaría el permiso de `POST`/`PUT` para todos, contra el
  contrato («permisos: igual que hoy»).
- **Componer el detalle después del commit.** Usaría el `CompaniesDbContext` con la transacción terminada (restricción del
  patrón).

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
| --- | --- |
| `Company.FillMissingEmail` | `src/Modules/Companies/Modules.Companies.Domain/Company.cs` (`SetWithholdingTaxRates`: devuelve si cambió; `Update`: normaliza antes de asignar, `EnsureActive`) |
| `ICompanyEmailCompletion` / `CompanyEmailCompletion` | `src/Modules/Companies/Modules.Companies.Application/CompanyProvisioning.cs` |
| Su prueba unitaria | `tests/Modules/Companies/Modules.Companies.UnitTests/CompanyProvisioningTests.cs` (dobles de `CompaniesTestDoubles.cs`) |
| `IWholesaleBillingCompanyEmail` | `IWholesaleSupplierLinker.UnlinkSupplierAsync` en `src/Modules/Wholesale/Modules.Wholesale.Application/Ports.cs` |
| `WholesaleBillingCompanyEmail` | `src/Bootstrapper/WholesaleSupplierLinker.cs` (`UnlinkSupplierAsync`) |
| Transacción en los handlers | `src/Modules/Wholesale/Modules.Wholesale.Application/DeleteDistributor.cs` |
| `WholesalePermissions.CompanyManage` y su prueba | `WholesalePermissions.PriceListManage` y `CompositionRootTests.ThePriceListPermissionIsCatalogsAndGoesToAdminOnly` |
| Códigos y excepciones | `WholesaleErrorCodes.DistributorCompanyInvalid`, `WholesaleConflicts.CompanyInvalid()` / `RelationshipInactive()` |
| Fake del puerto y orden de llamadas | `FakeSupplierLinker` (`DistributorFakes.cs`) con `Log` compartido y la prueba `DeleteAnAcceptedDistributorWithoutOrdersUnlinksTheSupplierInOneTransaction` |
| Prueba de integración del adaptador | `tests/Modules/Wholesale/Modules.Wholesale.IntegrationTests/WholesaleAdaptersTests.cs` (`SupplierLinkerCreatesThenReturnsTheSameSupplier`) |
| Regla de validación y su prueba | `DistributorWriteRules.cs` (`Email` de `DistributorProfileValidator`) y `DistributorWriteRulesTests.cs` |
| Campo nuevo en el DTO de opciones | `DistributorCompanyOptionDto.Eligible` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (códigos y campos sólo los del contrato); commits con
  `Session:` y `Co-Authored-By:`; nada en `main`.
- `CLAUDE.md` § Convenciones: APIs BFF y el motivo escrito en el DTO (`hasEmail`); aislamiento de tenant doble capa (el
  servicio de Companies busca con `tenantId`); texto libre lleva validador aunque el dominio valide; ningún status a mano en un
  handler (`ApiExceptionHandler`); auditoría y outbox en la misma transacción.
- `CLAUDE.md` § Convenciones: «Un permiso nuevo necesita dos mitades» — no aplica porque no es nuevo (`companies.company.manage`
  ya tiene definición y política); se repite el literal como `PriceListManage`.
- `CLAUDE.md` § Gotchas: editar `.cs` con la herramienta de edición, nunca `Set-Content` (mojibake); rutas absolutas del
  worktree; `dotnet build` sin pipe que esconda el exit code.
- `CLAUDE.md` § Verificación: el implementador corre unitarias e integración filtrada por nombre; nunca el gate.
- `.claude/rules/mayorista-compras.md`: el patrón de enrolar el `DbContext` de otro módulo en la transacción de Wholesale
  («Quitar el vínculo… `WholesaleSupplierLinker.UnlinkSupplierAsync` enrola el `SuppliersDbContext`»); «lo que Companies
  rechaza sale tal cual; no se traga»; la aceptación no cambia.
- `.claude/rules/sql-entre-modulos.md`: no se escribe `companies.companies` por SQL; se usa el servicio de Companies.
- `.claude/rules/pruebas-y-entorno-local.md`: harness compartido y stub de auth por headers (`X-Permissions`) en las pruebas de
  integración.

## 5. Archivos

Producción:

- `src/Modules/Companies/Modules.Companies.Domain/Company.cs` — `FillMissingEmail`.
- `src/Modules/Companies/Modules.Companies.Application/CompanyEmailCompletion.cs` (nuevo) — `ICompanyEmailCompletion` y su
  implementación.
- `src/Modules/Companies/Modules.Companies.Infrastructure/CompaniesInfrastructureExtensions.cs` — registro del servicio.
- `src/Modules/Wholesale/Modules.Wholesale.Domain/WholesaleErrorCodes.cs` — dos códigos.
- `src/Modules/Wholesale/Modules.Wholesale.Application/WholesaleConflicts.cs` — `CompanyEmailRequired()`,
  `CompanyEmailForbidden()`.
- `src/Modules/Wholesale/Modules.Wholesale.Application/WholesalePermissions.cs` — `CompanyManage` (literal repetido).
- `src/Modules/Wholesale/Modules.Wholesale.Application/Ports.cs` — `IWholesaleBillingCompanyEmail`.
- `src/Modules/Wholesale/Modules.Wholesale.Application/InviteDistributor.cs` — comando, handler (transacción, llenado,
  composición antes del commit), `DistributorTerms`.
- `src/Modules/Wholesale/Modules.Wholesale.Application/UpdateDistributor.cs` — comando y handler.
- `src/Modules/Wholesale/Modules.Wholesale.Application/DistributorWriteRules.cs` — regla de `BillingCompanyEmail`;
  `IsEmail` pasa a `internal static`.
- `src/Modules/Wholesale/Modules.Wholesale.Application/DistributorDtos.cs` — `HasEmail` con su motivo.
- `src/Modules/Wholesale/Modules.Wholesale.Application/GetDistributorOptions.cs` — llena `HasEmail`.
- `src/Modules/Wholesale/Modules.Wholesale.Api/WholesaleEndpoints.cs` — `BillingCompanyEmail` en los dos requests y su paso
  a los comandos; `<summary>` de los requests.
- `src/Bootstrapper/WholesaleBillingCompanyEmail.cs` (nuevo) — el adaptador que enrola `CompaniesDbContext`.
- `src/Bootstrapper/QepServiceCollectionExtensions.cs` — registro del adaptador.

Pruebas:

- `tests/Modules/Companies/Modules.Companies.UnitTests/CompanyTests.cs` — `FillMissingEmail`.
- `tests/Modules/Companies/Modules.Companies.UnitTests/CompanyEmailCompletionTests.cs` (nuevo) — el servicio.
- `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/DistributorFakes.cs` — `FakeCompanyLookup.Add(..., string? email =
  "ventas@mayorista.co")` y `FakeBillingCompanyEmail` con `Log` compartido.
- `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/DistributorWorld.cs` — expone el fake y lo pasa a los handlers.
- `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/DistributorBillingCompanyEmailTests.cs` (nuevo) — handlers de invitar,
  editar y opciones.
- `tests/Modules/Wholesale/Modules.Wholesale.UnitTests/DistributorWriteRulesTests.cs` — formato de `BillingCompanyEmail`.
- `tests/Modules/Wholesale/Modules.Wholesale.IntegrationTests/WholesaleApiHarness.cs` — `CreateCompanyAsync(..., string?
  email = "ventas@mayorista.co")`.
- `tests/Modules/Wholesale/Modules.Wholesale.IntegrationTests/DistributorBillingCompanyEmailApiTests.cs` (nuevo) — por HTTP.
- `tests/Modules/Wholesale/Modules.Wholesale.IntegrationTests/WholesaleAdaptersTests.cs` — el adaptador con y sin commit.
- `tests/ArchitectureTests/ArchitectureTests/CompositionRootTests.cs` — el literal `CompanyManage`.

Documentación:

- `README.md` — fila de `/wholesale/distributors` (§ rutas, línea ~1552), sección «Mayorista: listas de precios, distribuidores
  e invitación» (invitar) y «Editar un distribuidor»: `billingCompanyEmail`, `hasEmail` y los tres errores.
- `.claude/rules/mayorista-compras.md` — una viñeta: el correo de la empresa facturadora se llena con
  `WholesaleBillingCompanyEmail` enrolado en la transacción de Wholesale, y el detalle se compone antes del commit.

## 6. Pasos

Cada paso: primero la prueba (RED con su salida literal; si el fallo esperado es de compilación, la evidencia es el build),
luego el cambio. Un commit por paso.

**Paso 1 — Dominio de Companies.** Pruebas en `CompanyTests.cs`:
- `FillMissingEmailSetsTheEmailOfACompanyWithoutOne`: empresa creada sin correo; `FillMissingEmail(" Pagos@Mayorista.CO ",
  t)` devuelve `true`, `Email == "pagos@mayorista.co"`, `Version` sube 1, `UpdatedAt == t`.
- `FillMissingEmailNeverOverwritesAnExistingEmail`: empresa con `ventas@mayorista.co`; devuelve `false`, el correo y la
  `Version` no cambian (criterio 3).
- `FillMissingEmailRejectsAnInvalidEmail`: `"sin-arroba"` lanza `CompaniesDomainException` `companies.company.email_invalid`
  y no cambia nada.
- `FillMissingEmailOnAnInactiveCompanyIs422Inactive`: desactivada → `companies.company.inactive`.
Cambio: `public bool FillMissingEmail(string email, DateTimeOffset occurredAt)` en `Company`.

**Paso 2 — Servicio de Companies.** Pruebas en `CompanyEmailCompletionTests.cs` (dobles de `CompaniesTestDoubles.cs`):
- `FillsTheEmailAuditsAndSaves`: empresa sin correo → devuelve `true`, una auditoría `companies.company.updated` con el actor
  dado y un guardado.
- `AnExistingEmailIsLeftAloneWithoutAuditNorSave`: devuelve `false`, sin auditoría ni guardado.
- `AnUnknownCompanyIs404`: `ResourceNotFoundException` `companies.company.not_found` (empresa de otro tenant incluida).
Cambio: `public interface ICompanyEmailCompletion { Task<bool> FillMissingEmailAsync(Guid tenantId, Guid companyId, string
email, Guid actorUserId, CancellationToken cancellationToken); }`, `CompanyEmailCompletion(ICompanyRepository,
ICompaniesUnitOfWork, ICompaniesAuditPublisher, IClock)` y el registro en `CompaniesInfrastructureExtensions`.

**Paso 3 — Validación y opciones (Wholesale).** Pruebas:
- `DistributorWriteRulesTests`: `InviteWithAMalformedBillingCompanyEmailFailsOnBillingCompanyEmail` (`"sin-arroba"`, y uno de
  255 caracteres) y `UpdateWithAMalformedBillingCompanyEmailFailsOnBillingCompanyEmail`; `BlankBillingCompanyEmailIsValid`
  (`null`, `""`, `"  "`).
- `DistributorBillingCompanyEmailTests.OptionsCarryHasEmailPerCompany`: una empresa con correo y otra sin →
  `HasEmail` `true` / `false` (criterio 6).
Cambio: `BillingCompanyEmail` en los dos comandos (último parámetro opcional), regla en los dos validadores,
`DistributorCompanyOptionDto(..., bool Eligible, bool HasEmail)` y `GetDistributorOptionsHandler`. `FakeCompanyLookup.Add` con
`email`.

**Paso 4 — Invitar.** Pruebas en `DistributorBillingCompanyEmailTests.cs` (mundo con `DistributorRead`, `DistributorManage` y,
según el caso, `WholesalePermissions.CompanyManage`):
- `InviteWithACompanyWithoutEmailAndNoBillingCompanyEmailIs422CompanyEmailRequired`: `WholesaleDomainException`
  `wholesale.distributor.company_email_required`; `CallLog` vacío, sin distribuidor ni auditoría (criterio 1). Mismo resultado
  con `billingCompanyEmail = "  "`.
- `InviteWithBillingCompanyEmailFillsTheCompanyInsideTheInvitationTransaction`: `CallLog == ["BeginTransaction",
  "FillCompanyEmail({tenant},{company},pagos@mayorista.co,{subject})", "Save", "Commit", "Dispose"]`, y el detalle devuelto
  trae la empresa (criterio 2).
- `InviteWhoseSaveFailsDoesNotCommitTheCompanyEmail`: `FailNextSaveWith = ResourceConflictException`
  (`wholesale.distributor.identification_taken`) → la excepción sube y `CallLog == ["BeginTransaction", "FillCompanyEmail(…)",
  "Dispose"]`, sin `Commit` (criterio 2, la empresa no cambia).
- `InviteWithACompanyThatHasEmailIgnoresBillingCompanyEmail`: sin `CompanyManage` y con `billingCompanyEmail` → 201 lógico,
  `CallLog == ["BeginTransaction", "Save", "Commit", "Dispose"]` (criterio 3, y no hay 403).
- `InviteWithBillingCompanyEmailWithoutCompanyManageIs403CompanyEmailForbidden`: `RequestForbiddenException`
  `wholesale.distributor.company_email_forbidden`; `CallLog` vacío (criterio 4).
- `TheCompanyEmailCheckRunsAfterTheCompanyAndBeforeTheCity`: empresa inactiva sin correo → `company_invalid`; empresa sin
  correo y ciudad inexistente sin `billingCompanyEmail` → `company_email_required`.
Cambio: puerto `IWholesaleBillingCompanyEmail { Task FillMissingAsync(Guid tenantId, Guid companyId, string email, Guid
actorUserId, CancellationToken cancellationToken); }`; códigos y `WholesaleConflicts`; `WholesalePermissions.CompanyManage`;
`DistributorTerms.EnsureValidAsync(...) : Task<WholesaleCompanyRef>` y `DistributorTerms.BillingCompanyEmailToFill(
IExecutionContext executionContext, WholesaleCompanyRef company, string? billingCompanyEmail) : string?`; el handler con el
orden de § 2 (inyecta `IWholesaleBillingCompanyEmail`); `<summary>` del handler con el orden nuevo. `FakeBillingCompanyEmail`
y `DistributorWorld`.

**Paso 5 — Editar.** Pruebas en `DistributorBillingCompanyEmailTests.cs`:
- `UpdateChangingToACompanyWithoutEmailIs422CompanyEmailRequired` (criterio 5).
- `UpdateChangingToACompanyWithoutEmailFillsItInTheTransaction`: `CallLog == ["BeginTransaction", "FillCompanyEmail(…)",
  "Save", "Commit", "Dispose"]` y la relación queda con la empresa nueva.
- `UpdateChangingToACompanyWithoutEmailWithoutCompanyManageIs403CompanyEmailForbidden`.
- `UpdateKeepingACompanyWithoutEmailDoesNotAskForIt`: distribuidor sembrado con una empresa sin correo, `PUT` con el mismo
  `BillingCompanyId` y sin correo → pasa, sin `FillCompanyEmail` (criterio 5).
- `UpdateKeepingTheCompanyIgnoresBillingCompanyEmail`: mismo caso con `billingCompanyEmail` y sin `CompanyManage` → pasa, sin
  403 ni llenado.
Cambio: `UpdateDistributorHandler` con la verificación condicionada a `command.BillingCompanyId != distributor.BillingCompanyId`
y la transacción.

**Paso 6 — Adaptador y API.** Pruebas de integración (filtradas por nombre mientras se itera):
- `WholesaleAdaptersTests.BillingCompanyEmailCommitsWithTheWholesaleTransaction`: empresa sin correo; en un scope,
  `IWholesaleUnitOfWork.BeginTransactionAsync`, `FillMissingAsync`, `CommitAsync` → en un scope nuevo
  `IWholesaleCompanyLookup.FindAsync` trae el correo.
- `WholesaleAdaptersTests.BillingCompanyEmailRollsBackWithoutTheCommit`: igual pero `DisposeAsync` sin commit → sigue sin
  correo, y sin auditoría `companies.company.updated` de esa empresa en `platform.outbox_messages`.
- `WholesaleAdaptersTests.BillingCompanyEmailRequiresTheWholesaleTransaction`: sin transacción → `InvalidOperationException`.
- `DistributorBillingCompanyEmailApiTests` (empresa creada con `email: null`):
  - `InviteWithoutTheEmailIs422AndTheCompanyStaysWithoutEmail` (criterio 1).
  - `InviteWithTheEmailIs201AndTheCompanyKeepsIt`: 201 con `billingCompany` en el cuerpo; `GET /companies/{id}` trae el correo;
    hay una auditoría `companies.company.updated` de esa empresa en `platform.outbox_messages` (criterio 2).
  - `ARejectedInviteDoesNotTouchTheCompany`: con `billingCompanyEmail` y un documento ya tomado (409) o una ciudad inexistente
    (422) → la empresa sigue sin correo (criterio 2).
  - `InviteNeverOverwritesTheCompanyEmail`: empresa con `ventas@mayorista.co`, `billingCompanyEmail = otro@x.co` → 201 y el
    correo sigue igual (criterio 3).
  - `InviteWithTheEmailWithoutCompaniesManageIs403` (cliente con `PriceListManage`, `DistributorRead`, `DistributorManage` y
    sin `CompaniesPermissions.CompanyManage`) (criterio 4).
  - `InviteWithAMalformedEmailIs422OnBillingCompanyEmail`.
  - `UpdateToACompanyWithoutEmailRequiresIt` y `UpdateWithoutChangingTheCompanyDoesNotAskForTheEmail` (para lo segundo: invitar
    con una empresa con correo, quitarle el correo con `PUT /companies/{id}`, y editar el distribuidor con la misma empresa →
    200) (criterio 5).
  - `OptionsCarryHasEmail` (criterio 6).
- `CompositionRootTests.TheCompanyManageLiteralOfWholesaleIsCompaniesOne`: `Assert.Equal(CompaniesPermissions.CompanyManage,
  WholesalePermissions.CompanyManage)` y `Assert.Equal("companies.company.manage", ...)`.
Cambio: `WholesaleBillingCompanyEmail` y su registro; `BillingCompanyEmail` en `DistributorInviteRequest` y
`DistributorUpdateRequest` y su paso a los comandos; `WholesaleApiHarness.CreateCompanyAsync` con `email`.

**Paso 7 — Documentación.** `README.md` (fila de rutas, invitar, «Editar un distribuidor») y la viñeta de
`.claude/rules/mayorista-compras.md`. `docs/estado.md` no se toca en la rama (se actualiza en `develop` al mergear).

## 7. Atajos prohibidos

- Guardar la empresa en un commit aparte (antes o después del de Wholesale), o con `UpdateCompanyCommand` por el dispatcher.
- Escribir `companies.companies.email` con SQL crudo o asignar `Email` fuera de un método del agregado.
- Quitar el chequeo de `Version` o «releer y reintentar» para evitar el 412: el 412 es lo que protege el criterio 3.
- Exigir `companies.company.manage` en la política de la ruta o agregarlo a `RequireAuthorization` (cambia el permiso de todos).
- Componer el detalle después del commit con el `CompaniesDbContext` enrolado.
- Probar el adaptador con un doble de `ICompanyEmailCompletion` o del `DbContext`: la prueba del adaptador va contra Postgres.
- Validar el formato a mano en el handler en vez de la regla de FluentValidation (sin el mapa `errors`).
- Tragarse un `CompaniesDomainException` del llenado o traducirlo a un código de Wholesale.

## 8. Lo que queda al criterio del implementador

- Nombres de las pruebas y de los métodos privados, mientras digan qué pasa.
- Si el formato del correo de `CallLog` del fake incluye o no el actor, mientras la prueba afirme que el actor es el
  `SubjectId`.
- El texto de los mensajes de las excepciones nuevas (en español, tuteando).
- Cómo partir la prueba `TheCompanyEmailCheckRunsAfterTheCompanyAndBeforeTheCity` (una o dos).
- Si `ARejectedInviteDoesNotTouchTheCompany` usa el 409 de documento o el 422 de ciudad.
- La redacción de README y de la viñeta de la regla.

## Desviación registrada en la revisión

La regla de `BillingCompanyEmail` exige además un punto dentro del dominio, como `CompanyContactInfo`, y no sólo la forma
de `IsEmail` (§2): sin eso `pagos@mayorista` salía como `422 companies.company.email_invalid` sin mapa `errors`
(`246b80a87`). Se replica la condición porque Wholesale no referencia Companies.
