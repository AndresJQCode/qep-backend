# Maestros por defecto: empresa al crear el espacio de trabajo y lista base al activar mayorista

- **Fecha:** 2026-12-18.
- **Tarjeta:** 544 — `[backend]` (Trello, Lulo CRM). Nace de <https://trello.com/c/2hlZkg3U>.
- **Rama:** `feature/default-company-and-base-price-list`, desde `develop` `02626a5ce`.
- **Repos:** sólo `qep-backend`. No cambia ningún contrato HTTP: el frontend no necesita tarjeta.
- **Alcance de esta rama:** el **Bloque A** (lista base). El **Bloque B** (empresa por defecto) espera la decisión de
  producto **D-1** (al final de § 2) y **no se implementa en esta rama**.

## 1. Qué y por qué

### Copia literal de la tarjeta

> Título: 544 - [backend] Maestros por defecto: empresa al crear el tenant y lista de precios base al activar mayorista
>
> Qué y por qué: El owner pidió (tarjeta https://trello.com/c/2hlZkg3U): (1) que al crearse un tenant se cree una empresa por defecto; (2) que al crearse un mayorista (activar el módulo `wholesale` / primer uso) se cree una lista de precios base. Hoy el alta de un distribuidor falla en pantalla con `no-price-lists` y `no-eligible-company` hasta que alguien las crea a mano.
>
> Verificado en el código (develop, 2026-12-17): `CompanyProvisioning.EnsureFirstCompanyAsync` (`Modules.Companies.Application/CompanyProvisioning.cs`) ya crea la primera empresa de un tenant si no tiene ninguna; hoy lo llama `DistributorInvitationService.cs` (~l.241) al aceptar una invitación mayorista (vía `Bootstrapper/WholesaleCompanyProvisioning.cs`). `TenantRegistrationService.cs` (~l.403-419) corre pasos `ProvisionAsync` al registrar un tenant: confirmar si alguno crea la empresa. No encontré nada que cree una lista de precios base: buscar en `Modules.PriceLists`/Wholesale cómo se crea una lista hoy. (VERIFICA todo esto en el código; la tarjeta puede estar vieja.)
>
> Contrato: sin cambio de rutas ni campos esperado: provisión interna al crear el tenant y al activar el mayorista. Si hace falta tocar un contrato, dilo explícitamente.
>
> Requisitos: al crear un tenant, una empresa por defecto (idempotente, con EnsureFirstCompanyAsync; nunca una segunda si ya existe una). Al activar mayorista en un tenant, una lista de precios base (idempotente; ajuste 0 %). Migración o ajuste para tenants existentes sin ellas.
>
> Decisiones que la tarjeta deja con recomendación (TÓMALAS tal cual, regístralas en Diseño como «decisión tomada con la recomendación de la tarjeta»): nombre de la empresa por defecto = nombre del tenant, país del tenant y documento pendiente de completar (si el documento es obligatorio y no existe al crear el tenant, propón en el spec qué se guarda siguiendo cómo ya lo hace EnsureFirstCompanyAsync al aceptar una invitación; si de verdad no hay forma sin una decisión de producto, dilo en una sección `Decisiones abiertas` al final de Diseño); nombre de la lista base «Lista base» con ajuste 0 %; se completan los tenants existentes con una migración de datos que SÓLO AGREGA y sólo a tenants sin empresa o sin lista (nunca borra ni pisa valores). Para ese `Up`: la regla dura de CLAUDE.md prohíbe borrar o pisar datos; el spec debe decir explícitamente que el Up sólo inserta con NOT EXISTS, y evaluar si en vez de migración SQL conviene un job/servicio idempotente (justifica la elección con los patrones del repo; ver build-y-despliegue.md y sql-entre-modulos.md si hay SQL entre módulos). Respeta las capas y el ArchitectureTests: no referencies módulos que la arquitectura prohíbe; si necesitas una referencia nueva entre módulos, dilo y propón el puerto/adaptador en Bootstrapper como ya hace WholesaleCompanyProvisioning.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna — no cambia ninguna ruta, campo, código de error ni permiso. Lo que el cambio produce (la lista «Lista base») se
ve por los endpoints que ya existen, `GET /api/v1/tenants/{tenantId}/catalog/price-lists` y
`GET /api/v1/tenants/{tenantId}/wholesale/distributors/options`, con la forma de siempre.

### Criterios de aceptación

**Bloque A — lista base (se implementa en esta rama):**

- **CA-1.** Al prender `wholesale` en un espacio de trabajo ya creado que **no tiene ninguna lista de precios**, por cualquiera de los
  caminos que prenden módulos y llaman a `ITenantModulesActivated` (consola del operador, `ChangeTenantModulesHandler`; copia de
  módulos, `CopyTenantModulesHandler`; concesión, `TenantModuleGrantService`), queda exactamente una lista en `catalog.price_lists`
  con: `name = 'Lista base'`, `adjustment_percent = 0`, `visibility = 'AllActive'`, sin categorías, sin exclusiones (de categoría ni
  de producto), `show_prices = true`, `version = 1`.
- **CA-2.** Idempotente: si el espacio de trabajo ya tiene **al menos una** lista (cualquiera, con cualquier nombre), prender
  `wholesale` no crea ninguna. Apagar y volver a prender `wholesale` no crea una segunda «Lista base».
- **CA-3.** Dos provisiones a la vez sobre el mismo espacio de trabajo dejan a lo sumo una lista: la provisión toma un candado por
  tenant y vuelve a leer después de tomarlo.
- **CA-4.** Un fallo de la provisión no tumba la activación del módulo: se registra como `Error` con el id del tenant y no sube. La
  única excepción que sube es la cancelación que pidió quien llama.
- **CA-5.** La creación queda auditada como `catalog.price_list.created`, recurso `price_list`, con el actor de sistema
  (`Guid.Empty`) y los campos de `PriceListTerms.WrittenFields`, en el mismo guardado que la lista (outbox de Catalog).
- **CA-6.** Espacios de trabajo existentes: una migración de Catalog cuyo `Up` **sólo inserta** (`INSERT … SELECT … WHERE NOT EXISTS
  … ON CONFLICT DO NOTHING`) crea «Lista base» en todo espacio de trabajo con `wholesale` en estado `active`, sin ninguna lista y sin
  fila en `tenancy.tenant_deletions`. No actualiza ni borra ninguna fila; correrla dos veces no agrega una segunda lista.
- **CA-7.** Sin cambio de contrato ni de permisos: con la lista base creada, `GET …/wholesale/distributors/options` la devuelve en
  `priceLists` y el panel de invitar del frontend deja de mostrar `no-price-lists` (lo decide `priceLists.length === 0` en
  `qep-frontend/src/routes/_authenticated/wholesale/distributors.tsx`, leído en `develop` el 2026-12-18).

**Bloque B — empresa por defecto (condicionado a D-1; no se implementa en esta rama):**

- **CA-8.** Al crear un espacio de trabajo (signup o espacio de trabajo de un miembro) queda una empresa por defecto con el nombre
  del espacio de trabajo y su país, con el documento pendiente de completar; nunca una segunda si ya tiene una.
- **CA-9.** Los espacios de trabajo existentes sin ninguna empresa reciben la por defecto con una escritura que sólo agrega.

## 2. Diseño

### Lo verificado en el código (develop `02626a5ce`, 2026-12-18)

- **Ningún paso del alta crea una empresa.** `TenantRegistrationService` corre los `INewTenantProvisioning` registrados
  (`ProvisionAsync`, l. 415-421, y `ProvisionWithoutFailingAsync`, l. 397-412). Hay dos, en
  `src/Bootstrapper/Registration/TenancyRegistration.cs` l. 138-139: `TenantRolesProvisioning` (roles) y
  `QuotationsNewTenantProvisioning` (compra mínima). Ninguno toca Companies.
- **`EnsureFirstCompanyAsync` existe y la llama sólo la aceptación de una invitación**
  (`DistributorInvitationService.CompleteAsync`, l. 233-241), con los datos que el mayorista escribió al invitar (documento y
  ciudad incluidos). Si la invitación no trae ciudad, **no crea empresa** y deja un `Information` (l. 243-246).
- **No existe `Modules.PriceLists`.** La lista de precios es el agregado `PriceList` de Catalog
  (`src/Modules/Catalog/Modules.Catalog.Domain/PriceList.cs`); hoy sólo la crea `CreatePriceListHandler`
  (`Modules.Catalog.Application/PriceListHandlers.cs`), con permiso `catalog.price_list.manage`. Mayorista la lee por
  `IWholesalePriceLists` (`src/Bootstrapper/WholesalePriceLists.cs`). Nada crea una lista base.
- **`wholesale` no nace con ningún alta:** no está en `TenantModuleKeys.DefaultForNewTenants` ni en
  `WholesaleModuleSets.InvitedDistributor`. Sólo se prende sobre un espacio de trabajo ya creado, y los tres caminos que lo hacen
  (`ChangeTenantModulesHandler`, `CopyTenantModulesHandler`, `TenantModuleGrantService`) llaman a `ITenantModulesActivated`
  después de su commit, con las claves que pasaron a activas.
- **`no-eligible-company` no lo arregla una empresa sin documento.** El panel lo muestra si ninguna empresa activa tiene
  `eligible = true`, y `WholesaleCompanyLookup.ToRef` calcula `Eligible` por el tipo de documento admitido por un proveedor (D-2 del
  plan mayorista fase 2, ruling W16): la empresa facturadora del mayorista es la identidad del proveedor en el espacio de trabajo
  del distribuidor. Ver D-1.

### Bloque A: la lista base

**Decisión tomada con la recomendación de la tarjeta:** el nombre es «Lista base» y el ajuste, 0 %. Con eso, la visibilidad es
`AllActive` (todos los productos activos), sin exclusiones y con `ShowPrices = true`, los valores por defecto de `PriceList.Create`.

Piezas, por capa:

1. **Catalog.Application — `IBasePriceListProvisioning` y `BasePriceListProvisioning`** (archivo nuevo
   `src/Modules/Catalog/Modules.Catalog.Application/BasePriceListProvisioning.cs`). Es un alta **del sistema**, como
   `ICompanyProvisioning`: sin `IExecutionContext` ni permiso, porque no la pide una persona.

   ```csharp
   public interface IBasePriceListProvisioning
   {
       /// Crea «Lista base» si el tenant no tiene ninguna lista. Devuelve el id de la creada, o null si ya tenía alguna
       /// y no se escribió nada.
       Task<Guid?> EnsureBaseListAsync(Guid tenantId, CancellationToken cancellationToken);
   }

   public static class PriceListProvisioningLock
   {
       public const int Namespace = BuildingBlocks.Application.AdvisoryLockNamespaces.PriceListProvisioning;
   }

   public sealed class BasePriceListProvisioning(
       IPriceListRepository priceLists,
       ICatalogUnitOfWork unitOfWork,
       ICatalogAuditPublisher auditPublisher,
       IClock clock) : IBasePriceListProvisioning
   {
       public const string BaseListName = "Lista base";
       private static readonly Guid SystemActorId = Guid.Empty;
       // EnsureBaseListAsync: BeginTransactionAsync → LockPriceListProvisioningAsync(tenantId) → ListAsync(tenantId);
       // si Count > 0, return null. Si no: PriceList.Create(tenantId, BaseListName, 0m, PriceListVisibility.AllActive, [], now),
       // priceLists.Add, auditPublisher.PublishResource(tenantId, SystemActorId, PriceListAuditActions.Created,
       // PriceListAuditActions.PriceListResource, list.Id.ToString(), PriceListTerms.WrittenFields, now),
       // SaveChangesAsync, CommitAsync; return list.Id.Value.
   }
   ```

   La regla «sólo si no tiene ninguna» se lee **con el candado ya tomado**, igual que `CompanyProvisioning.ProvisionAsync`: dos
   activaciones a la vez no leen las dos «no hay». El índice único `IX_price_lists_tenant_normalized_name` no basta para esto: sólo
   frena dos listas con el mismo nombre, no una «Lista base» al lado de una lista que otra petición creó en el mismo instante.

2. **BuildingBlocks.Application — `AdvisoryLockNamespaces.PriceListProvisioning = 20261135`.** Sigue la serie que no es fecha
   (20261131-20261134). `AdvisoryLockNamespaceTests` exige que el valor viva en ese catálogo y que el módulo use un alias
   (`PriceListProvisioningLock.Namespace`).

3. **Catalog.Application/Infrastructure — `ICatalogUnitOfWork.LockPriceListProvisioningAsync(Guid tenantId, CancellationToken)`**,
   implementado en `CatalogUnitOfWork` como `CompaniesUnitOfWork.LockProvisioningAsync`: exige transacción abierta (si no,
   `InvalidOperationException`) y ejecuta
   `SELECT pg_advisory_xact_lock({PriceListProvisioningLock.Namespace}, hashtext({tenantId:D}))`. El SQL vive en Infrastructure:
   Application no referencia EF ni Npgsql (`CatalogLayerTests`).

4. **Bootstrapper — `WholesaleBasePriceListActivation : ITenantModulesActivated`** (archivo nuevo
   `src/Bootstrapper/WholesaleBasePriceListActivation.cs`). Tenancy → Catalog, disparado por la clave de Mayorista: vive en el
   composition root porque es una regla que cruza tres módulos (Tenancy dispara, Wholesale la motiva, Catalog es dueño del dato) y
   ninguno de los tres debe conocer a los otros por esto. No agrega ninguna referencia entre módulos: Bootstrapper ya referencia
   Catalog.Application y Tenancy.Application.
   - Si `keys` no contiene `TenantModuleKeys.Wholesale`, no hace nada.
   - Si la contiene, crea un scope propio (`IServiceScopeFactory.CreateAsyncScope()`), resuelve `IBasePriceListProvisioning` y llama
     `EnsureBaseListAsync(tenantId.Value, cancellationToken)`. El scope propio es para que, si falla, la lista que quedó rastreada en
     el `CatalogDbContext` no se quede en el scope de la petición del operador (`WmsModuleActivation` lo resuelve con
     `DiscardPendingChanges`; `ICatalogUnitOfWork` no lo tiene y agregarlo sólo para esto es más superficie que un scope).
   - Atrapa con `catch (Exception exception) when (exception is not OperationCanceledException ||
     !cancellationToken.IsCancellationRequested)`, registra un `Error` con `[LoggerMessage]` que nombra el tenant, y no relanza
     (mismo contrato que `TenantRolesModuleActivation` y `WmsModuleActivation`: el módulo ya quedó prendido).
   - Se registra en `WholesaleRegistration.AddWholesaleModule`:
     `services.AddScoped<Modules.Tenancy.Application.ITenantModulesActivated, WholesaleBasePriceListActivation>();`.
     `IBasePriceListProvisioning` se registra en `CatalogInfrastructureExtensions` (junto a `IPriceListRepository`), como
     `ICompanyProvisioning` en `CompaniesInfrastructureExtensions`.

5. **Catalog.Infrastructure — migración `AddBasePriceListsForWholesaleTenants`** (los espacios de trabajo que ya tienen `wholesale`
   prendido). Se genera con `dotnet ef migrations add AddBasePriceListsForWholesaleTenants --project
   src/Modules/Catalog/Modules.Catalog.Infrastructure --context CatalogDbContext -o Persistence/Migrations` (no hay cambio de
   modelo: sale vacía y se le agrega el SQL). El `Up` **sólo inserta**, con `NOT EXISTS` y `ON CONFLICT DO NOTHING`:

   ```sql
   DO $$
   BEGIN
       IF to_regclass('tenancy.tenant_modules') IS NOT NULL AND to_regclass('tenancy.tenant_deletions') IS NOT NULL THEN
           INSERT INTO catalog.price_lists
               (id, tenant_id, name, adjustment_percent, visibility, category_ids, excluded_category_ids,
                excluded_product_ids, show_prices, version, created_at, updated_at)
           SELECT gen_random_uuid(), m.tenant_id, 'Lista base', 0, 'AllActive',
                  '{}'::uuid[], '{}'::uuid[], '{}'::uuid[], true, 1, now(), now()
           FROM tenancy.tenant_modules m
           WHERE m.module_key = 'wholesale'
             AND m.status = 'active'
             AND NOT EXISTS (SELECT 1 FROM catalog.price_lists p WHERE p.tenant_id = m.tenant_id)
             AND NOT EXISTS (SELECT 1 FROM tenancy.tenant_deletions d WHERE d.tenant_id = m.tenant_id)
           ON CONFLICT DO NOTHING;
       END IF;
   END $$;
   ```

   - `normalized_name` no se escribe: es columna calculada (`lower(name)`, almacenada).
   - `tenancy.tenant_modules` y `tenancy.tenant_deletions` se leen por nombre: Tenancy migra antes que Catalog en `Program.cs`
     (`InitializeTenancyDatabaseAsync` es el primero del lambda de `RunUnderStartupLockAsync`), y la guarda `to_regclass` deja correr
     la migración en una base sin Tenancy (las pruebas de Catalog), igual que `AddOperatorShifts` (Wms) y `AddOrderDate`
     (Quotations). Un espacio de trabajo con eliminación pedida, en cualquier estado, no recibe nada: el purgador de Catalog ya pudo
     pasar.
   - `ON CONFLICT DO NOTHING` (sin destino) cubre la carrera con un `POST` de lista de un pod viejo durante el despliegue: si choca
     el índice único, la fila se omite y el arranque no se cae.
   - Sin auditoría: una migración no escribe en el outbox (mismo criterio que las demás migraciones de datos del repo).
   - **`Down` vacío, con un comentario**: la regla permite `DELETE` en el `Down`, pero no hay cómo distinguir la «Lista base» de este
     `Up` de una que el tenant creó, editó o asignó a un distribuidor; borrarla rompería `distributors.price_list_id`.
   - **Despliegue:** aditiva. Sólo agrega filas con la forma que el código viejo ya lee; no necesita corte.

**Por qué una migración y no un job/servicio idempotente al arrancar.** El precedente de servicio es `TenantRoleStartupSeeding`
(repara en cada arranque, dentro de `RunUnderStartupLockAsync`). Corre **en cada arranque**, y para no revivir un rol borrado
necesita una marca por tenant (`ITenantRoleSeedStore`). Aquí no hay marca: un servicio de arranque le volvería a crear «Lista base»
en cada despliegue al mayorista que borró todas sus listas a propósito. La migración corre **una sola vez** por base (historial de
EF), que es justo «completar los tenants existentes». Los nuevos los cubre el gancho de activación. Agregar una tabla de marcas sólo
para esto sería una pieza nueva sin necesidad.

**Alternativas descartadas:**

- **Camino corto: crear la lista dentro del handler de opciones de Mayorista (`GetDistributorOptionsHandler`) cuando viene vacía
  («primer uso»).** Un `GET` que escribe; Mayorista tendría que escribir en Catalog, y la carrera de dos `GET` a la vez no tiene
  candado. Descartado.
- **`CatalogModuleActivation` dentro de Catalog.Application (como `WmsModuleActivation`).** Catalog tendría que saber que `wholesale`
  necesita una lista; esa regla es de la relación entre módulos, y el precedente para eso es el adaptador de Bootstrapper
  (`TenantRolesModuleActivation`, `WholesaleCompanyProvisioning`).
- **Crear la lista en Bootstrapper con `CatalogDbContext` y SQL de candado a mano (como `CompanyDefaultTaxRates`).** Ese adaptador lo
  hace porque escribe en dos `DbContext` en una transacción. Aquí todo es de Catalog: la regla va en su Application y el candado en
  su unidad de trabajo, como `CompanyProvisioning`.
- **Sólo el índice único como árbitro de la carrera.** No impide «Lista base» junto a otra lista creada en el mismo instante (CA-3).
- **Además un `INewTenantProvisioning` que mire si el tenant nace con `wholesale`.** Ningún alta lo concede hoy; sería código sin
  camino que lo ejerza.

### Bloque B: la empresa por defecto

**Decisión tomada con la recomendación de la tarjeta:** nombre = nombre del espacio de trabajo (`Tenant.DisplayName`), país = el del
espacio de trabajo (`Tenant.Country`) y documento pendiente de completar.

Lo que el código no deja hacer sin una decisión de producto: una `Company` válida exige número de documento (`CompanyWriteRules`:
`TaxId` `NotEmpty`), tipo de documento admitido por el país (`Company.Create` → `EnsureDocumentTypeAllowed`; la columna
`document_type` no admite nulo) y ciudad (`CityId` en `CO`, `CityName` fuera; `EnsureValidLocation`). Al crear el espacio de trabajo
no existe ninguno de los tres: `TenantRegistrationData` trae nombre, slug, cultura, zona, formato de fecha, país, idioma y nombre del
owner. El precedente que pide la tarjeta (`EnsureFirstCompanyAsync` al aceptar una invitación) **no guarda nada pendiente**: usa el
documento y la ciudad que escribió el mayorista y, si falta la ciudad, no crea la empresa. Seguirlo al pie de la letra es no crear
empresa en el alta, que contradice el requisito. Por eso el Bloque B queda en D-1.

Restricciones que cualquier opción de D-1 tiene que respetar (verificadas, para quien la construya):

- Un paso nuevo de `INewTenantProvisioning` corre también en el alta de un distribuidor invitado (`RegisterInvitedTenantAsync`), y
  después `DistributorInvitationService` llama `EnsureCompanyAsync` con el borrador del mayorista: el distribuidor quedaría con **dos**
  empresas. El paso tiene que saltarse el alta por invitación (o la aceptación pasar a `EnsureFirstCompanyAsync`).
- `INewTenantProvisioning.ProvisionAsync` sólo recibe el `TenantId`; `EnsureFirstCompanyAsync` pide `actorUserId`. Habría que leer el
  owner del tenant o usar el actor de sistema (`Guid.Empty`).
- Una empresa con documento pendiente **no** quita `no-eligible-company`: la identidad del proveedor del distribuidor necesita un
  documento real (D-2, W16).

### Decisiones abiertas

- **D-1 (producto, owner): cómo nace la empresa por defecto sin documento ni ciudad.** El owner ya lo decidió una vez en el spec de
  onboarding (`docs/superpowers/specs/2026-10-21-onboarding-design.md`, **D-6**, 2026-10-21; spec «en pausa»): la empresa nace con el
  nombre del espacio de trabajo y NIT y ciudad vacíos, con un estado «datos incompletos». Ese spec deja sin decidir cómo reacciona
  cada módulo que usa la empresa (cotización, PDF, pedido, Shopify, POS). Opciones:
  - **(a) Estado «datos incompletos» en Companies (el D-6 del onboarding).** `Company` gana una marca de incompleta, las columnas de
    documento y ciudad se vuelven opcionales sólo para ella (migración de expansión), `Eligible = false` mientras siga incompleta, y
    cada consumidor de una empresa (Quotations, Pos, Store, Shopify, Invoicing/Siigo, Hr, Payroll, Support, Wholesale) la rechaza o la
    trata aparte hasta que se complete. Cumple lo que el owner pidió dos veces. Cuesta varias tarjetas (Companies más cada consumidor
    y el frontend de Empresas) y, por sí sola, no quita `no-eligible-company`: el mayorista igual escribe su NIT.
  - **(b) Pedir tipo y número de documento y ciudad en el alta.** La empresa nace completa y elegible y el error desaparece de verdad.
    Cambia el contrato del registro en los dos repos y suma fricción a todo espacio de trabajo nuevo, que es lo que el D-6 quería
    evitar.
  - **(c) No crear la empresa en el backend.** El panel `no-eligible-company` del frontend abre el formulario de empresa ya llenado con
    el nombre y el país del espacio de trabajo. Sólo una tarjeta `[frontend]`. No cumple «crear al crear el tenant».
  - **(d) Valores de relleno (NIT `0`, una ciudad fija).** Descartada: inventa datos, y la empresa saldría elegible con un NIT falso
    que se copiaría como identidad del proveedor en el espacio de trabajo de cada distribuidor.

  **Recomiendo (a)**, en una tarjeta propia de Companies que retome el D-6 del onboarding, porque es lo que el owner ya decidió dos
  veces y no inventa datos. Cuesta bastante más que (c): Companies, una migración de expansión y un cambio en cada consumidor de la
  empresa, más el frontend. Si lo que el owner quiere hoy es sólo destrabar la invitación del mayorista, (c) lo logra con una tarjeta
  de frontend y deja (a) para cuando se retome el onboarding.

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| `BasePriceListProvisioning` (alta del sistema con candado por tenant y relectura) | `src/Modules/Companies/Modules.Companies.Application/CompanyProvisioning.cs` |
| `PriceListProvisioningLock` (alias del namespace) | `CompanyProvisioningLock` en el mismo archivo de arriba |
| `ICatalogUnitOfWork.LockPriceListProvisioningAsync` / `CatalogUnitOfWork` | `CompaniesUnitOfWork.LockProvisioningAsync` en `src/Modules/Companies/Modules.Companies.Infrastructure/Persistence/CompaniesUnitOfWork.cs` |
| Alta de la lista y su auditoría | `CreatePriceListHandler` en `src/Modules/Catalog/Modules.Catalog.Application/PriceListHandlers.cs` |
| Actor de sistema `Guid.Empty` en una auditoría de Catalog | `src/Bootstrapper/CompanyDefaultTaxRates.cs` (`actorId ?? Guid.Empty`) |
| `WholesaleBasePriceListActivation` | `src/Bootstrapper/TenantRolesModuleActivation.cs` (filtro de clave: `src/Modules/Wms/Modules.Wms.Application/Inventory/WmsModuleActivation.cs`) |
| Scope propio en Bootstrapper | `src/Bootstrapper/TenantRoleStartupSeeding.cs` (`CreateAsyncScope`) |
| Migración que inserta leyendo `tenancy.*` con `to_regclass` | `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/Migrations/20261201224358_AddOperatorShifts.cs` |
| `BasePriceListProvisioningTests` (unitaria con dobles de persistencia) | `tests/Modules/Catalog/Modules.Catalog.UnitTests/DeleteProductHandlerTests.cs` y `tests/Modules/Companies/Modules.Companies.UnitTests/CompanyProvisioningTests.cs` |
| `BasePriceListProvisioningLockTests` (candado tomado a mano, espera en `pg_locks`) | `tests/Bootstrapper/Bootstrapper.UnitTests/CompanyReferenceLockTests.cs` y las pruebas de carrera que describe `.claude/rules/companies.md` (última viñeta) |
| `BasePriceListOnWholesaleActivationTests` | `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/WarehouseSeedOnActivationTests.cs` |
| `WholesaleBasePriceListActivationTests` | `tests/Bootstrapper/Bootstrapper.UnitTests/TenantRolesModuleActivationTests.cs` |
| `BasePriceListBackfillMigrationTests` | `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/ProductTracksInventoryMigrationTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: **el `Up` de una migración nunca borra datos** (este `Up` sólo inserta; antes del merge se revisan los
  `Up` nuevos y se le informa al owner el resultado); **TDD obligatorio** con evidencia literal de RED y GREEN; **no inventar** (por
  eso el Bloque B espera D-1); **la autoridad es el código**; commits con `Session:` y `Co-Authored-By:`; nunca en `develop` ni
  `main`.
- `CLAUDE.md` § Convenciones del backend: capas verificadas por `tests/ArchitectureTests/` (nada de EF/Npgsql en
  `Modules.Catalog.Application`); aislamiento de tenant: todo método de repositorio recibe `tenantId`; auditoría y outbox en la misma
  transacción; backend for frontend (la pantalla ya sabe dibujar la lista; no se agrega nada al DTO).
- `CLAUDE.md` § Gotchas: editar los `.cs` con la herramienta de edición (nunca `Set-Content`); `dotnet build … | tail` miente el exit
  code; un subagente en un worktree usa rutas absolutas.
- `.claude/rules/build-y-despliegue.md`: toda migración es expand/contract (ésta es aditiva y lo dice); migraciones con el factory de
  diseño (`dotnet ef migrations add … --project … --context CatalogDbContext -o Persistence/Migrations`); un log con argumento
  calculado rompe el build (`CA1873`, `CS9113`); no hay hosted service nuevo, así que `MultiReplicaInventory` no cambia.
- `.claude/rules/sql-entre-modulos.md`: la migración lee `tenancy.tenant_modules (tenant_id, module_key, status)` y
  `tenancy.tenant_deletions (tenant_id)` por nombre; lleva su entrada en esa regla y su prueba (`BasePriceListBackfillMigrationTests`).
- `.claude/rules/companies.md`: no aplica al Bloque A (no escribe referencias a empresas). Aplica al Bloque B cuando se construya.
- `.claude/rules/tenancy-y-servicios.md`: «Un tenant nace con la moneda de su país y con compra mínima de 1 unidad» es el precedente
  de `INewTenantProvisioning` para el Bloque B; los ganchos corren después del commit y no son atómicos con el alta.
- `.claude/rules/mayorista-compras.md`: «La lista de un distribuidor es una lista de Catalog» (por eso la lista base es un
  `PriceList` de Catalog) y «La empresa del distribuidor nace en el accept» (la restricción de las dos empresas del Bloque B).
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica nueva con unitarias; host con Postgres sólo para lo que toca la base o el HTTP;
  una prueba de migración usa `StartEmptyDatabaseAsync`; una prueba que baja de versión vuelve a la última antes de usar la API.
- `docs/glosario.md`: **Espacio de trabajo** (`Tenant`) y **Empresa** (`Company`) en los textos; en el código, los nombres de
  siempre.
- Atajos: `~/.claude/plugins/cache/qcode-dev-ai/qcode-dev-ai/0.37.0/docs/atajos.md`.

## 5. Archivos

**Crear:**

- `src/Modules/Catalog/Modules.Catalog.Application/BasePriceListProvisioning.cs` — `IBasePriceListProvisioning`,
  `PriceListProvisioningLock` y `BasePriceListProvisioning`: crea «Lista base» bajo candado si el tenant no tiene ninguna lista.
- `src/Bootstrapper/WholesaleBasePriceListActivation.cs` — `ITenantModulesActivated`: con `wholesale` entre las claves, llama a la
  provisión en un scope propio; registra el fallo y no lo deja subir.
- `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/Migrations/<timestamp>_AddBasePriceListsForWholesaleTenants.cs`
  (y su `.Designer.cs`, generado) — el `INSERT … WHERE NOT EXISTS` de los espacios de trabajo existentes; `Down` vacío y comentado.
- `tests/Modules/Catalog/Modules.Catalog.UnitTests/BasePriceListProvisioningTests.cs` — la regla de la provisión con dobles de
  repositorio, unidad de trabajo, auditoría y reloj.
- `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/BasePriceListProvisioningLockTests.cs` — la relectura bajo el candado contra
  Postgres real.
- `tests/Modules/Catalog/Modules.Catalog.IntegrationTests/BasePriceListBackfillMigrationTests.cs` — la migración contra una base vacía
  con réplicas a mano de las dos tablas de Tenancy.
- `tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests/BasePriceListOnWholesaleActivationTests.cs` — de punta a punta por la
  consola del operador.
- `tests/Bootstrapper/Bootstrapper.UnitTests/WholesaleBasePriceListActivationTests.cs` — filtro de clave, fallo registrado y
  cancelación.

**Modificar:**

- `src/BuildingBlocks/BuildingBlocks.Application/AdvisoryLockNamespaces.cs` — `PriceListProvisioning = 20261135`, con su
  `<summary>`.
- `src/Modules/Catalog/Modules.Catalog.Application/ICatalogUnitOfWork.cs` — `LockPriceListProvisioningAsync`.
- `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/CatalogUnitOfWork.cs` — su implementación.
- `src/Modules/Catalog/Modules.Catalog.Infrastructure/CatalogInfrastructureExtensions.cs` — registra `IBasePriceListProvisioning`.
- `src/Bootstrapper/Registration/WholesaleRegistration.cs` — registra `WholesaleBasePriceListActivation` como
  `ITenantModulesActivated`.
- `tests/Modules/Catalog/Modules.Catalog.UnitTests/DeleteProductHandlerTests.cs`, `ExternalProductWriterTests.cs` y
  `TaxUnitOperatorHandlerTests.cs` — sólo para que sigan compilando: sus dobles de `ICatalogUnitOfWork` agregan el método nuevo
  (`=> Task.CompletedTask`).
- `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/Migrations/CatalogDbContextModelSnapshot.cs` — sólo si `ef` lo
  cambia; sin cambio de modelo no debería, y un diff vacío o de formato no se commitea.
- `.claude/rules/sql-entre-modulos.md` — entrada de la migración (tablas y columnas de `tenancy` que lee y la prueba que la amarra).
- `.claude/rules/mayorista-compras.md` — una viñeta: prender `wholesale` siembra «Lista base» si el tenant no tiene ninguna
  (`WholesaleBasePriceListActivation`), y los existentes la recibieron por `AddBasePriceListsForWholesaleTenants`.

**No se tocan:** `docs/estado.md` y su registro (se actualizan en `develop` al mergear); ningún DTO, endpoint, permiso ni política;
`tests/ArchitectureTests/` (sólo se corre).

## 6. Pasos

Bloque A, en un solo bloque de implementación. Cada paso: la prueba primero (RED con su salida literal), después el cambio (GREEN).

1. **Provisión, sin candado todavía** (CA-1, CA-2, CA-5).
   - Pruebas, en `BasePriceListProvisioningTests` (dobles en memoria de `IPriceListRepository`, `ICatalogUnitOfWork`,
     `ICatalogAuditPublisher` e `IClock`, como los de `DeleteProductHandlerTests`):
     - `CreatesTheBaseListWhenTheTenantHasNone`: devuelve un id; el repositorio quedó con una sola lista del tenant con
       `Name == "Lista base"`, `AdjustmentPercent == 0m`, `Visibility == PriceListVisibility.AllActive`, `CategoryIds` vacía,
       `Exclusions` vacía, `ShowPrices == true`; se guardó y se confirmó la transacción.
     - `AuditsTheBaseListAsCreatedBySystem`: una sola auditoría con acción `"catalog.price_list.created"`, recurso `"price_list"`, id
       de la lista creada, actor `Guid.Empty` y campos `name, adjustmentPercent, visibility, categoryIds, showPrices, exclusions`.
     - `DoesNothingWhenTheTenantAlreadyHasAList`: con una lista «Mayoristas» del tenant, devuelve `null`, no agrega ninguna, no
       audita y no guarda.
     - `ListsOfAnotherTenantDoNotCount`: con una lista de otro tenant, crea «Lista base» para el pedido.
   - Cambio: `IBasePriceListProvisioning` y `BasePriceListProvisioning` (transacción, `ListAsync`, `PriceList.Create`, `Add`,
     `PublishResource`, `SaveChangesAsync`, `CommitAsync`), sin el candado. Registrar en `CatalogInfrastructureExtensions`.

2. **Candado por tenant y relectura** (CA-3).
   - Prueba, en `BasePriceListProvisioningLockTests` (Catalog.IntegrationTests, host y base del harness de Catalog):
     `EnsureWaitsForTheTenantLockAndSeesTheListCreatedMeanwhile`. Una conexión propia abre transacción, toma
     `pg_advisory_xact_lock(PriceListProvisioningLock.Namespace, hashtext('<tenant>'))` e inserta por SQL una lista «Mayoristas» del
     tenant; la prueba lanza `EnsureBaseListAsync` desde un scope del host, espera hasta ver en `pg_locks` un candado `advisory` con
     `granted = false` (con tope de tiempo, no con `Task.Delay` solo), confirma su transacción y espera la tarea. Afirma: devolvió
     `null` y el tenant tiene **una** lista, «Mayoristas». RED esperado: sin candado, la provisión no espera, lee «no hay» y deja dos
     listas (o la espera en `pg_locks` nunca aparece).
   - Cambio: `AdvisoryLockNamespaces.PriceListProvisioning = 20261135`; alias `PriceListProvisioningLock`;
     `ICatalogUnitOfWork.LockPriceListProvisioningAsync` y su implementación en `CatalogUnitOfWork` (exige transacción); los tres dobles
     de prueba de `ICatalogUnitOfWork` agregan el método; `BasePriceListProvisioning` toma el candado justo después de abrir la
     transacción y antes de `ListAsync`. Correr `AdvisoryLockNamespaceTests` (ArchitectureTests) en verde.

3. **Gancho de activación, de punta a punta** (CA-1, CA-2, CA-7).
   - Pruebas, en `BasePriceListOnWholesaleActivationTests` (Tenancy.IntegrationTests, misma fábrica y ayudas que
     `WarehouseSeedOnActivationTests`: `RegisterAsync`, `ChangeModuleAsync`):
     - `TurningOnWholesaleSeedsTheBaseList`: tras `ChangeModuleAsync(factory, tenant, "wholesale", "active")`,
       `catalog.price_lists` del tenant tiene una fila con `name = 'Lista base'`, `adjustment_percent = 0`,
       `visibility = 'AllActive'`, `show_prices = true`, `cardinality(category_ids) = 0`, `cardinality(excluded_category_ids) = 0`,
       `cardinality(excluded_product_ids) = 0` y `version = 1`.
     - `TurningWholesaleOffAndOnAgainDoesNotAddASecondList`: activo → inactivo → activo deja una sola lista.
     - `ATenantWithAPriceListGetsNoBaseList`: con una lista insertada antes de prender `wholesale`, después sigue habiendo sólo esa.
   - Cambio: `WholesaleBasePriceListActivation` (filtro de `TenantModuleKeys.Wholesale`, scope propio, llamada a la provisión) y su
     registro en `WholesaleRegistration.AddWholesaleModule`.

4. **El gancho no tumba la activación** (CA-4).
   - Pruebas, en `WholesaleBasePriceListActivationTests` (Bootstrapper.UnitTests; el doble es de `IBasePriceListProvisioning`, el
     puerto que el adaptador usa, como `TenantRolesModuleActivationTests` dobla `ITenantRoleSeeder`; el `IServiceScopeFactory` sale de
     un `ServiceCollection` con ese doble):
     - `TurningOnWholesaleEnsuresTheBaseListOfTheTenant`: con `[Orders, Wholesale]`, una llamada con el id del tenant.
     - `AnActivationWithoutWholesaleDoesNothing`: con `[Wms]`, ninguna llamada.
     - `AFailureIsLoggedAsAnErrorAndDoesNotThrow`: el doble lanza; no sube, hay una entrada `Error` cuyo mensaje contiene el id del
       tenant y cuya excepción es la lanzada.
     - `ACancellationRequestedByTheCallerPropagates`: con el token cancelado y el doble lanzando `OperationCanceledException`, la
       excepción sube.
   - Cambio: el `try/catch` con filtro y el `[LoggerMessage]` de nivel `Error` en `WholesaleBasePriceListActivation` (si el paso 3 ya
     lo trajo, el RED de este paso se muestra quitándolo un momento, y se dice así en la evidencia).

5. **Los espacios de trabajo que ya tienen `wholesale`** (CA-6).
   - Pruebas, en `BasePriceListBackfillMigrationTests` (Catalog.IntegrationTests, `StartEmptyDatabaseAsync`; antes de migrar crea a
     mano `tenancy.tenant_modules (tenant_id uuid, module_key varchar(32), status varchar(16))` y
     `tenancy.tenant_deletions (tenant_id uuid, status varchar(16))`; migra Catalog hasta la migración anterior, siembra, y migra
     hasta la última):
     - `TheMigrationAddsTheBaseListOnlyToWholesaleTenantsWithoutLists`. Siembra: A con `wholesale` `active` y sin listas; B con
       `wholesale` `active` y una lista «Mayoristas» (`version = 3`); C con `wholesale` `inactive`; D sólo con `catalog`; E con
       `wholesale` `active` y una fila en `tenant_deletions`. Afirma: A tiene una lista «Lista base» con los valores de CA-1; B sigue
       con una sola lista, «Mayoristas», con `version = 3` y su `updated_at` intacto; C, D y E no tienen listas.
     - `RunningTheMigrationAgainDoesNotAddASecondList`: con A ya sembrado, migra a la anterior y otra vez a la última; A sigue con una
       sola lista.
     - `TheMigrationRunsWithoutTenancyTables`: sin las tablas de `tenancy`, migrar hasta la última no falla y no crea listas.
   - Cambio: generar `AddBasePriceListsForWholesaleTenants` y escribir el `Up` de § 2 (bloque A, pieza 5) y el `Down` vacío comentado.

6. **Reglas del repo.**
   - Sin prueba: es documentación. Entrada en `.claude/rules/sql-entre-modulos.md` (la migración, las dos tablas de `tenancy` con sus
     columnas, y que la amarra `BasePriceListBackfillMigrationTests`) y viñeta en `.claude/rules/mayorista-compras.md`. Commit
     `docs:` aparte.

7. **Bloque B (CA-8, CA-9): no se implementa en esta rama.** Queda esperando D-1. Cuando el owner la responda, el Bloque B va en una
   tarjeta propia con su spec (Companies y cada consumidor si es (a); registro en los dos repos si es (b); una tarjeta `[frontend]` si
   es (c)). El implementador de esta rama **no** toca Companies, `INewTenantProvisioning` ni `TenantRegistrationService`.

Verificación del implementador: build de `src/Api`, `Modules.Catalog.UnitTests`, `Bootstrapper.UnitTests` y `ArchitectureTests`
completos, y la integración filtrada por las clases nuevas (`BasePriceListProvisioningLockTests`,
`BasePriceListBackfillMigrationTests`, `BasePriceListOnWholesaleActivationTests`). El gate (`.\scripts\test-feature.ps1`) lo corre
quien cierra la rama, no el implementador.

## 7. Atajos prohibidos

- **Crear la lista en un `GET`** (`GetDistributorOptionsHandler` o el listado de listas) cuando viene vacía.
- **Reusar `CreatePriceListHandler` con un `IExecutionContext` falso** o con un permiso inventado para que pase la autorización: el alta
  del sistema es una pieza propia sin permiso, como `ICompanyProvisioning`.
- **Arbitrar la carrera atrapando el 23505 / `catalog.price_list.name_taken`** y tragándolo: el candado y la relectura son la causa;
  el `catch` sería el síntoma.
- **Declarar el namespace del candado con un número fuera de `AdvisoryLockNamespaces`**, o reusar uno existente
  (`CompanyProvisioning`, `CompanyDefaultTaxRates`).
- **SQL o EF en `Modules.Catalog.Application`** para el candado.
- **Un `UPDATE`, `DELETE` o `ON CONFLICT … DO UPDATE` en el `Up`**, o un backfill que «corrija» listas existentes (por ejemplo,
  renombrar una lista a «Lista base»).
- **Un servicio de arranque que siembre en cada despliegue** sin marca: revive la lista que el tenant borró.
- **Un `catch` vacío o sin log** en el gancho, o uno que también se trague la cancelación pedida.
- **Valores de relleno para la empresa** (NIT `0`, ciudad fija) o empezar el Bloque B sin D-1.
- **Pruebas que no protegen:** afirmar que se llamó a `LockPriceListProvisioningAsync` en la unitaria (lo prueba el paso 2 contra la
  base); «probar» la carrera con `Task.Delay` solo; simular `IBasePriceListProvisioning` en la prueba de punta a punta del paso 3;
  calcular el valor esperado con las mismas constantes del código (los esperados son literales: `"Lista base"`, `0`, `"AllActive"`).

## 8. Lo que queda al criterio del implementador

- El timestamp de la migración (lo da `ef`) y el texto de los comentarios y del mensaje del log, siempre que el log nombre el tenant
  y no lleve datos personales.
- La forma de los dobles de las pruebas unitarias (clases privadas por archivo o una compartida en el proyecto de pruebas).
- Cómo espera la prueba del paso 2 a que aparezca el candado en `pg_locks` (sondeo con tope de tiempo), y el tope.
- Si la prueba del paso 3 inserta la lista previa por SQL o por `POST …/catalog/price-lists` con un cliente del tenant.
- Si `ListsOfAnotherTenantDoNotCount` sobra porque el doble del repositorio ya filtra por tenant: puede fundirse con
  `CreatesTheBaseListWhenTheTenantHasNone` siempre que la siembra incluya una lista de otro tenant.
- El orden de registro de `WholesaleBasePriceListActivation` respecto de los otros `ITenantModulesActivated`: da igual, porque cada
  uno registra su fallo y no lo deja subir.
