# 880 - Cotización de proyecto: las empresas y cuentas que se pueden elegir en «Precio y pagos»

- Tarjeta: <https://trello.com/c/eOcT0img>. Sale de la decisión abierta 2 del spec de `qep-frontend`
  `docs/superpowers/specs/2026-12-15-projects-quotation-pricing-design.md` (líneas 593-596).
- Rama: `feature/project-quotation-billing-options-880`, desde `develop` `da0aa5904`.

En las rutas, `Q` es `src/Modules/Quotations/Modules.Quotations` (`Q.Application/X.cs` es
`src/Modules/Quotations/Modules.Quotations.Application/X.cs`), `T` es `tests/Modules/Quotations/Modules.Quotations` y `B` es
`tests/Bootstrapper/Bootstrapper.UnitTests`.

## 1. Qué y por qué

Pedido, literal de la tarjeta:

> En «Precio y pagos» de una cotización de proyecto, la empresa facturadora y su cuenta se eligen con GET /companies y GET /companies/{id}, que exigen
> companies.company.read. Quien tiene projects.manage y no ese permiso no puede elegirlas: la pantalla muestra la guardada de sólo lectura, missing[] sigue
> diciendo BillingAccountMissing y la cotización no pasa a la vista del cliente ni se envía. Se pide que la cotización traiga las opciones elegibles, con
> projects.manage como única condición (Backend for Frontend).

Respuesta literal del owner (2026-12-27): «Crea la tarjeta backend».

Contrato propuesto en la tarjeta, literal:

> una lista de opciones elegibles (empresa activa: id y nombre; cada cuenta con lo que QuotationBillingAccountRequest necesita para guardarse y con su
> moneda), en orden, visible con projects.manage y sin companies.company.read. Recomendación: una lectura propia de la cotización (por ejemplo GET
> /projects/quotations/{id}/billing-options), pedida al abrir la sección, y no dentro del detalle, que se relee con cada escritura.

> Errores: ninguno nuevo. Sin projects.manage, 403 como el resto de las rutas de precio.
> No cambia: GET /companies y su permiso; el cuerpo de PUT …/pricing y de POST …/pricing/preview; los dos códigos quotation.billing.*; missing[].

Requisitos, literales:

> - Las opciones son las mismas que hoy puede guardar quien sí tiene companies.company.read (empresas activas y sus cuentas con banco y número); la empresa
>   guardada que dejó de estar activa sigue viajando en el detalle, como hoy.
> - No abrir datos de la empresa más allá de lo que el selector muestra (nombre, banco, tipo y número de cuenta, moneda).
> - La pestaña «Cobros» del proyecto tiene el mismo caso con los ajustes de cobro (pendiente de https://trello.com/c/6YnEK1wE): si la lectura sirve para los
>   dos, decirlo en el cierre.

Criterios de aceptación, literales:

- CA-1: Un miembro con projects.manage y sin companies.company.read recibe las empresas y cuentas elegibles de la cotización, con una prueba.
- CA-2: Sin projects.manage la lectura responde 403, con una prueba.
- CA-3: Una cuenta de esa lista se guarda en PUT …/pricing sin quotation.billing.account_not_found, con una prueba.

Prototipo: ninguno
Necesidad: ninguna
Evidencia: ninguna

Atajos aprobados por el owner: ninguno. Términos nuevos: ninguno. Se usa **Empresa** (`Company`) de `docs/glosario.md`, nunca «compañía».

## 2. Diseño

### 2.1 Lo verificado en el código

- `GET /companies` y `GET /companies/{companyId}` exigen `CompaniesPermissions.CompanyRead` en la política y otra vez en el handler. No se tocan.
- `QuotationBillingAccountVerifier` es la única comprobación al guardar, y acepta:
  - **una cuenta de la empresa:** banco sin mayúsculas, número exacto y moneda; la moneda tiene que ser del catálogo (`Currencies.Normalize`), y eso se comprueba
    antes que la empresa;
  - **una empresa sin cuenta:** banco y número en blanco. No busca cuenta e ignora la moneda del cuerpo; queda la del documento;
  - **una empresa inactiva:** no mira `IsActive`, a propósito, para poder volver a guardar una cotización cuya empresa se dio de baja.
- `Company` no deja repetir una cuenta: `CompanyBankAccount.DeduplicationKey` (banco sin mayúsculas, número y moneda) es la misma clave con la que compara el
  verificador. Una opción nunca es ambigua. Mismo banco y número en dos monedas son dos cuentas, y las dos se ofrecen.
- Una empresa sin ninguna cuenta es válida (`CompanyWriteRules`: «la lista vacía es válida»).
- La pantalla de hoy (`qep-frontend`, rama `develop`, `QuoteBillingCard`) ofrece todas las empresas activas, también las que no tienen cuentas, y siempre agrega
  «Sin cuenta». De cada cuenta pinta banco, número y moneda; **no** pinta el tipo.
- `ActiveBillingAccountOptions.ListAsync` (Bootstrapper) ya es la regla compartida de «qué se puede ofrecer»: sólo empresas activas, en orden por empresa,
  banco y número sin la cultura del servidor. Con `includeWithoutAccount: true` cada empresa activa sale además una vez con banco, número y moneda nulos.
- `ListStoreBillingAccounts` (Store, `GET …/settings/billing-accounts`) es el mismo caso ya resuelto: lectura propia, con el permiso de la pantalla.

### 2.2 Contrato

`GET /api/v1/tenants/{tenantId}/projects/quotations/{quotationId}/billing-options`, sin parámetros, sin `If-Match` y sin `ETag`.

```json
{
  "companies": [
    {
      "id": "0197…",
      "name": "Azul Ltda.",
      "accounts": [
        { "bankName": "Bancolombia", "accountNumber": "009", "currency": "COP" },
        { "bankName": "Bancolombia", "accountNumber": "010", "currency": "USD" }
      ]
    },
    { "id": "0198…", "name": "Verde S.A.S.", "accounts": [] }
  ]
}
```

| Campo | Tipo | Regla |
| --- | --- | --- |
| `companies` | lista, nunca nula | Las empresas activas del tenant, por nombre sin mayúsculas (`OrdinalIgnoreCase`). Vacía si no hay |
| `companies[].id` | `Guid` | El `companyId` de `billingAccount` |
| `companies[].name` | `string` | |
| `companies[].accounts` | lista, nunca nula | Por banco sin mayúsculas y luego por número (`Ordinal`). Vacía si la empresa no tiene |
| `accounts[].bankName`, `accountNumber`, `currency` | `string`, nunca nulos | Tal como los tiene la empresa: se copian a `billingAccount` |

**Toda empresa de la lista se puede guardar también sin cuenta** (`{ companyId, bankName: null, accountNumber: null, currency: null }`), tenga o no cuentas. No viaja como una
fila: la pantalla ya pinta «Sin cuenta» siempre.

| Caso | Respuesta |
| --- | --- |
| `projects.manage`, con o sin `companies.company.read`, en cualquier etapa y estado | 200 |
| Sin `projects.manage` (también el estimador) | 403 |
| La ruta nombra otro tenant | 403 `authorization.denied`, nunca 404 |
| Módulo `projects` apagado | 403 `tenancy.module_not_enabled` |
| No existe, está eliminada o no tiene plan (una de productos) | 404 `quotation.quotation.not_found` |

No hay códigos nuevos ni 422. No cambian `PUT …/pricing`, su vista previa, el detalle, `missing[]`, `/companies` ni ningún permiso.

### 2.3 Lista y guardado coinciden

- **Nada de lo ofrecido se rechaza por la cuenta.** Todo sale de lo que la empresa tiene guardado, con la misma clave del verificador. El único hueco sería una cuenta anterior
  a la regla del catálogo, con una moneda que `Currencies` no conoce: el verificador la rechaza, así que el handler no la ofrece.
- **Lo que se puede guardar y no se ofrece:** una empresa inactiva y sus cuentas. Es lo mismo que hoy: la pantalla sólo lista activas y la guardada viaja en
  `pricing.billingAccount` del detalle.
- Entre leer y guardar, alguien puede quitar la cuenta o borrar la empresa. Ahí `PUT …/pricing` responde sus 422 `quotation.billing.*` de siempre.

### 2.4 Piezas

- **Puerto, `Q.Application`:** `IProjectQuotationBillingOptions`. Quotations no referencia Companies.

  ```csharp
  public interface IProjectQuotationBillingOptions
  {
      Task<IReadOnlyList<ProjectQuotationBillingCompanyOption>> ListAsync(Guid tenantId, CancellationToken cancellationToken);
  }
  ```

- **DTO, `Q.Application`:** el motivo BFF va escrito en el `<summary>`: por qué no se usa `/companies`, y que toda empresa admite «sin cuenta».

  ```csharp
  public sealed record ProjectQuotationBillingOptionsDto(IReadOnlyList<ProjectQuotationBillingCompanyOption> Companies);
  public sealed record ProjectQuotationBillingCompanyOption(Guid Id, string Name, IReadOnlyList<ProjectQuotationBillingAccountOption> Accounts);
  public sealed record ProjectQuotationBillingAccountOption(string BankName, string AccountNumber, string Currency);
  ```

- **Consulta y handler, `Q.Application`:** `GetProjectBillingOptionsQuery(Guid TenantId, Guid QuotationId) : IQuery<ProjectQuotationBillingOptionsDto>` y
  `GetProjectBillingOptionsHandler(IQuotationRepository, IProjectQuotationBillingOptions, IExecutionContext, ITenantModules)`. En este orden:
  1. `ProjectQuotationAccess.EnsureManagerAsync` (tenant, permiso y módulo);
  2. `ProjectQuotationLoader.LoadUntrackedAsync`, sólo como guarda del 404;
  3. `ListAsync`, y de cada empresa sólo las cuentas con `Currencies.IsSupported(account.Currency)`. La empresa queda aunque se quede sin cuentas.
- **Adaptador, Bootstrapper:** `ProjectQuotationBillingOptions(ICompanyRepository companies)`. Llama
  `ActiveBillingAccountOptions.ListAsync(companies, tenantId, currency: null, cancellationToken, includeWithoutAccount: true)`, agrupa por `CompanyId` (`GroupBy` conserva el
  orden) y pone en `Accounts` las filas con `BankName` no nulo. La fila sin cuenta es la que hace que una empresa sin cuentas aparezca. No decide nada más.
- **Ruta, `Q.Api`:** `group.MapGet("/{quotationId:guid}/billing-options", GetBillingOptionsAsync)` con `RequireAuthorization(QuotationsPermissions.ProjectManage)`,
  `Produces<ProjectQuotationBillingOptionsDto>()` y los `ProducesProblem` 403 y 404, junto a las rutas de precio.
- **Registro:** el handler y el adaptador, a mano, en `QuotationsRegistration`. Sin permiso ni política nuevos.

### 2.5 La pestaña «Cobros»

**Esta lectura no sirve para los ajustes de cobro del proyecto.** `PUT /projects/{id}/billing/settings` es del módulo Projects, exige `projects.billing.manage` y no
`projects.manage`, sólo acepta cuentas en la moneda del plan, y un proyecto en blanco no tiene cotización. Lo que sí se reutiliza es la regla `ActiveBillingAccountOptions`, con un
puerto y un adaptador propios de Projects. Quien cierra la rama lo dice en la tarjeta y en la del frontend.

### 2.6 Decisiones

Decisión tomada: una lectura propia, `GET …/projects/quotations/{id}/billing-options`, y no un campo del detalle; alternativa: sumarla a `ProjectQuotationDto`; se deshace con: revertir el commit del paso 3.
Decisión tomada: las cuentas viajan agrupadas por empresa dentro de `{ companies: [...] }`, con `id` y `name`; alternativa: la lista plana de Store y de agentes de IA; se deshace con: cambiar los tres records y el adaptador antes de que el frontend la consuma.
Decisión tomada: una empresa activa sin cuentas viaja con `accounts: []`, y «sin cuenta» no es una fila sino una regla escrita en el DTO; alternativa: omitirla, o mandar una fila con nulos como Store; se deshace con: quitar `includeWithoutAccount` del adaptador.
Decisión tomada: el tipo de cuenta no viaja, porque el selector no lo pinta y el guardado no lo pide; alternativa: sumar `accountType`; se deshace con: agregar el campo a `ActiveBillingAccountOption` y al DTO (aditivo).
Decisión tomada: una cuenta con moneda fuera del catálogo no se ofrece, porque guardarla falla; alternativa: ofrecerla y que falle al guardar; se deshace con: quitar el filtro del handler.
Decisión tomada: responde 200 en cualquier etapa y estado, como `GET …/client-view`; alternativa: 422 `quotation.project.stage_invalid` fuera de precio, como la vista previa; se deshace con: llamar `EnsureProjectPricingStage()` en el handler.
Decisión tomada: sin `ETag`, porque la respuesta depende de las empresas y no de la versión de la cotización; alternativa: mandar la versión como `client-view`; se deshace con: agregar el encabezado en el endpoint.

### 2.7 Alternativas descartadas

- **Camino corto: abrir `GET /companies` a `projects.manage`.** Entregaría NIT, dirección, teléfono y correo, y cambia un permiso.
- **Camino corto: llamar a `ICompanyRepository` desde Quotations.** Quotations no referencia Companies; lo frena `ArchitectureTests`.
- **Camino corto: copiar en el adaptador el filtro de activas y el orden.** Sería una segunda regla que diverge de la de Store y agentes de IA.
- **Agregar el método a `IQuotationCompanyLookup`.** Ese puerto verifica una empresa y trae las inactivas; mezclar «ofrecer» le da dos reglas y obliga a tocar todos sus dobles.
- **`GET /projects/billing-options`, sin cotización.** Se aparta de la ruta recomendada en la tarjeta y tampoco serviría para «Cobros», por el permiso (§2.5).

## 3. Código a imitar

| Pieza | Imita a |
| --- | --- |
| Consulta y handler | `Q.Application/GetProjectClientView.cs` (acceso y carga); `src/Modules/Store/Modules.Store.Application/ListStoreBillingAccounts.cs` (qué lee y por qué) |
| Puerto | `src/Modules/Store/Modules.Store.Application/IStoreBillingAccounts.cs` |
| DTO con nota BFF | `Q.Application/ProjectClientViewDtos.cs`; `AgentEditorDto` en `src/Modules/Ai/Modules.Ai.Application/AgentDtos.cs` |
| Adaptador | `src/Bootstrapper/AiQuotationBillingAccounts.cs` y `src/Bootstrapper/StoreBillingAccounts.cs` (`ListAsync`) |
| Ruta | `GET /{quotationId}/client-view` en `Q.Api/ProjectQuotationEndpoints.cs`, sin el `ETag` |
| Registro | `src/Bootstrapper/Registration/QuotationsRegistration.cs`: `GetProjectClientViewHandler` e `IQuotationCompanyLookup` |
| Prueba del adaptador | `B/AiQuotationBillingAccountsTests.cs` |
| Pruebas del handler | `T.UnitTests/DuplicateProjectQuotationHandlerTests.cs` (403, módulo apagado y sin plan) |
| Pruebas por HTTP | `T.IntegrationTests/ProjectPricingApiTests.cs` con `ProjectPricingSupport` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Convenciones del backend»: backend for frontend con el motivo en el DTO, colecciones completas aunque estén vacías, y doble capa de tenant (política y handler), 403 y
  nunca 404. «Reglas duras»: TDD con RED y GREEN literales, no inventar, y la línea `Session:` en cada commit.
- `.claude/rules/quotations-pos-catalog.md`: las rutas `/projects/quotations` responden 404 a una cotización sin plan.
- `.claude/rules/companies.md`: esta lectura no escribe referencias, así que no toma `CompanyReferenceLock`; el guardado ya lo toma en `QuotationsUnitOfWork`.
- `.claude/rules/sql-entre-modulos.md`: se lee por `ICompanyRepository`, sin SQL crudo; no suma columnas leídas por nombre.
- `.claude/rules/projects.md`: el dinero de un proyecto va con `projects.billing.manage`; por eso «Cobros» queda aparte.
- `.claude/rules/pruebas-y-entorno-local.md`: lo que no toca HTTP ni base se prueba en unitarias; la integración usa `SharedQuotationsHost`.
- `tests/ArchitectureTests/`: capas y referencias entre módulos. No se modifica ninguna.

## 5. Archivos

Crear:

- `Q.Application/IProjectQuotationBillingOptions.cs`: el puerto hacia Companies.
- `Q.Application/ProjectQuotationBillingOptionsDtos.cs`: los tres records con su nota BFF.
- `Q.Application/GetProjectBillingOptions.cs`: la consulta y su handler.
- `src/Bootstrapper/ProjectQuotationBillingOptions.cs`: el adaptador, que agrupa la regla compartida.
- `B/ProjectQuotationBillingOptionsTests.cs`: agrupación, orden, activas y empresa sin cuentas.
- `B/SearchableCompanies.cs`: el doble de `ICompanyRepository` que hoy es privado de `AiQuotationBillingAccountsTests`, movido para no copiarlo.
- `T.UnitTests/GetProjectBillingOptionsHandlerTests.cs`: permisos, módulo, 404, etapa y moneda.
- `T.IntegrationTests/ProjectQuotationBillingOptionsApiTests.cs`: CA-1, CA-2 y CA-3 por HTTP.

Modificar:

- `Q.Api/ProjectQuotationEndpoints.cs`: la ruta y su método.
- `src/Bootstrapper/Registration/QuotationsRegistration.cs`: los dos registros.
- `src/Bootstrapper/ActiveBillingAccountOptions.cs`: sólo comentarios, porque hoy dicen que la opción «sin cuenta» la pide sólo la tienda y nombran dos consumidores.
- `B/AiQuotationBillingAccountsTests.cs`: usa el doble movido; sus afirmaciones no cambian.
- `README.md`: la fila en la tabla de rutas de «Cotización de proyecto (precio y plan de pagos)».
- `.claude/rules/quotations-pos-catalog.md`: una viñeta.

Sin migración. `docs/glosario.md` no cambia. `docs/estado.md` y su registro los actualiza quien mergea, en `develop`.

## 6. Pasos

Un solo bloque y un implementador. Cada paso es un commit, con la prueba primero, y todos los mensajes terminan con la línea `Session:` del encargo.

1. **El adaptador.** Commit `feat: list the billing companies a project quotation can choose (880)`.

   Mueve primero `SearchableCompanies` a su archivo (`internal sealed`) y deja `AiQuotationBillingAccountsTests` en verde. Luego escribe en
   `ProjectQuotationBillingOptionsTests`:

   - `OnlyActiveCompaniesAreOfferedWithTheirAccountsInStableOrder`: «verde S.A.S.» con Davivienda 002 COP, Bancolombia 010 USD y Bancolombia 009 COP, en ese orden; «Azul Ltda.» con Bogotá
     777 COP; «Antigua S.A.», inactiva, con una cuenta. Afirma, con literales, Azul [Bogotá 777 COP] y luego verde [Bancolombia 009 COP, Bancolombia 010 USD, Davivienda 002 COP]. Antigua no
     sale.
   - `ACompanyWithoutAccountsIsOfferedWithAnEmptyList`: una empresa activa sin cuentas sale una vez, con `Accounts` vacía; una con cuentas no trae ninguna fila de más.
   - `WithoutActiveCompaniesTheListIsEmpty`: sólo una inactiva → lista vacía.

   Compara campo por campo (`Id`, `Name` y la lista `Accounts`): la igualdad de un record no compara el contenido de sus listas.

   RED: de compilación, no existen el puerto, los records ni el adaptador. Cambio: esos tres archivos, el registro
   `services.AddScoped<IProjectQuotationBillingOptions, ProjectQuotationBillingOptions>()` y los comentarios de `ActiveBillingAccountOptions`.

   ```powershell
   dotnet test tests/Bootstrapper/Bootstrapper.UnitTests --filter "FullyQualifiedName~BillingOptionsTests|FullyQualifiedName~AiQuotationBillingAccountsTests"
   ```

2. **El caso de uso (CA-2).** Commit `feat: read the billing options with projects.manage only (880)`. `GetProjectBillingOptionsHandlerTests`, con un doble del puerto que devuelve empresas fijas y
   guarda los tenants que le pidieron:

   - `WhoManagesProjectsReadsTheOptionsWithoutReadingCompanies`: `StubExecutionContext` que niega `"companies.company.read"` → las empresas y cuentas del doble, en su orden, y
     el puerto recibió el tenant de la consulta.
   - `WithoutManageOrInAnotherTenantIsForbiddenBeforeAnything`: sobre una cotización sin plan, para que el 403 le gane al 404. Sin `projects.manage`, y con otro `TenantId` en la
     consulta → `RequestForbiddenException` `authorization.denied`; el puerto no se consultó.
   - `WithTheModuleOffIsModuleNotEnabled`: `FixedTenantModules` sin `TenantModuleKeys.Projects` → `tenancy.module_not_enabled`.
   - `AQuotationWithoutAPlanIsNotFound`: `ResourceNotFoundException` `quotation.quotation.not_found`.
   - `TheOptionsAreServedInEveryStage`: una en estimación, y `ProjectClientResponseTests.Ready()` → las dos responden.
   - `AnAccountInAnUnsupportedCurrencyIsNotOffered`: una empresa con una cuenta `COP` y otra `ZZZ` → sólo la `COP`; una empresa cuya única cuenta es `ZZZ` sigue saliendo, con
     `Accounts` vacía.

   RED: de compilación, no existe el handler. Cambio: `GetProjectBillingOptions.cs`:

   ```csharp
   public Task<ProjectQuotationBillingOptionsDto> HandleAsync(GetProjectBillingOptionsQuery query, CancellationToken cancellationToken)
   ```

   ```powershell
   dotnet test tests/Modules/Quotations/Modules.Quotations.UnitTests --filter "FullyQualifiedName~GetProjectBillingOptionsHandlerTests"
   ```

3. **La ruta (CA-1, CA-2, CA-3).** Commit `feat: expose GET billing-options of the project quotation (880)`. `ProjectQuotationBillingOptionsApiTests`, con `IClassFixture<SharedQuotationsHost>`
   y `ProjectPricingSupport.SetUpAsync`. El líder de la prueba es `SeedProjectMemberAsync` más `CreateClient` con sólo `QuotationsPermissions.ProjectRead` y `ProjectManage`: **no** uses
   `setup.Manager` para leer las opciones, porque trae `companies.company.read`.

   - `WhoManagesProjectsWithoutReadingCompaniesGetsTheOptionsAndSavesThem` (CA-1 y CA-3):
     1. Con `setup.Manager` crea una empresa con cuenta COP (`CreateCompanyWithBankAccountAsync`), una sin cuentas (`POST /companies` con `bankAccounts: []`) y una tercera que desactiva
        (`POST /companies/{id}/deactivate`).
     2. El líder recibe 403 en `GET /companies` y 200 en `billing-options`: las dos activas, por nombre; la primera con su banco, número y `COP`, la otra con `accounts: []`; la desactivada no
        está. No trae `ETag`.
     3. `PropertyNamesDeep` sin repetir es exactamente `companies`, `id`, `name`, `accounts`, `bankName`, `accountNumber`, `currency`: ni NIT ni dirección.
     4. El líder guarda `PUT …/pricing` con la cuenta **leída de la respuesta** (`PricingBody(billingAccount: …)`) → 200 y `pricing.billingAccount` con esa empresa, banco y número.
     5. Con la versión nueva guarda la empresa sin cuentas, con banco, número y moneda nulos → 200 y `bankName` nulo.
   - `BillingOptionsNeedProjectsManage` (CA-2): `setup.Estimator` (`projects.read`) → 403; el gestor de otro tenant, con el módulo prendido → 403 `authorization.denied`.
   - `AQuotationThatIsNotAPlanHasNoBillingOptions`: un id inexistente y una de `CreateQuotationAsync` → 404 `quotation.quotation.not_found`.

   Y en `ProjectPricingApiTests.EveryPricingRouteWithTheModuleOffIs403ModuleNotEnabled`, suma `GET …/billing-options` a las rutas que recorre.

   RED: corre primero `WhoManagesProjectsWithoutReadingCompaniesGetsTheOptionsAndSavesThem` y falla con el 404 de una ruta que no existe. Cambio: la ruta con
   `GetBillingOptionsAsync` y el registro `IQueryHandler<GetProjectBillingOptionsQuery, ProjectQuotationBillingOptionsDto>` → `GetProjectBillingOptionsHandler`. Sin ese registro, la ruta
   responde 500.

   Antes de correr, mira que no haya otra corrida de integración en la máquina.

   ```powershell
   dotnet test tests/Modules/Quotations/Modules.Quotations.IntegrationTests -e DOCKER_HOST=npipe://./pipe/kiri --filter "FullyQualifiedName~ProjectQuotationBillingOptionsApiTests|FullyQualifiedName~EveryPricingRouteWithTheModuleOffIs403ModuleNotEnabled" -- xUnit.MaxParallelThreads=4
   ```

4. **Documentos.** Commit `docs: document the billing options of the project quotation (880)`.
   - `README.md`: la fila `GET /billing-options`, sin `If-Match`: qué trae, que sólo pide `projects.manage`, que toda empresa admite «sin cuenta» y que las inactivas no salen.
   - `.claude/rules/quotations-pos-catalog.md`: qué se ofrece para cobrar sale de `ActiveBillingAccountOptions` (tienda, agentes de IA y cotización de proyecto) y qué se acepta, de
     `QuotationBillingAccountVerifier`; si cambia uno, revisa el otro. Cita este spec.

   Después corren completos `Modules.Quotations.UnitTests`, `Bootstrapper.UnitTests` y `ArchitectureTests`, y compila `src/Api`. El gate lo corre quien cierra la rama.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 1, 2, 3 |
| CA-2 | 2, 3 |
| CA-3 | 3 |

## 7. Atajos prohibidos

- Aflojar el permiso de `/companies`, o pedir `companies.company.read` en la ruta nueva.
- Confiar sólo en la política de la ruta y no revalidar en el handler, o saltarse la carga de la cotización porque la lista «no depende de ella»: un id de una cotización de productos tiene que
  dar 404.
- Repetir en el adaptador el filtro de activas o el orden, en vez de usar `ActiveBillingAccountOptions`.
- Filtrar la moneda en `ActiveBillingAccountOptions`: cambiaría en silencio lo que ofrecen la tienda y los agentes de IA.
- Cambiar `QuotationBillingAccountVerifier` para que rechace inactivas: rompería volver a guardar una cotización cuya empresa se dio de baja.
- Devolver `QuotationCompanyRef` o la respuesta de Companies: abre NIT, dirección y teléfono.
- Copiar `SearchableCompanies` en la prueba nueva, en vez de moverlo.
- Probar CA-1 con `setup.Manager`, que sí lee empresas, o CA-3 con la cuenta que devolvió el ayudante y no con la leída de la respuesta: las dos pasarían sin probar nada.

## 8. Lo que queda al criterio del implementador

- Los nombres de los métodos privados y de los ayudantes de prueba, y el nombre inventado de las empresas de prueba.
- Si los tres records van en un archivo, como dice §5, o junto al puerto.
- La redacción de los comentarios, del README y de la regla, mientras digan lo de §2.
- Si las pruebas dejan archivo de evidencia (`evidence:`), como sus vecinas.

Risk: bajo. Es una lectura aditiva, sin migración ni permisos nuevos. Lo delicado es que muestra cuentas bancarias a quien no lee empresas: lo pidió el owner, y lo acota el DTO, que no tiene dónde poner nada más.
