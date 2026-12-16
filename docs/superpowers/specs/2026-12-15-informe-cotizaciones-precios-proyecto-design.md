# Informe de cotizaciones: las de proyecto sólo con `projects.manage` (tarjeta 518)

Rama `feature/report-hides-project-prices`, parte de `develop` en `ce1cb8c51`. Tarjeta <https://trello.com/c/TicIpCjq>.
Plan cerrado: el implementador no decide el diseño, sólo lo que dice la sección 8.

Pedido (copia literal de la descripción de la tarjeta):

> 518 - [backend] Informe de cotizaciones: ocultar los precios de proyecto a quien no tenga projects.manage.
> Qué y por qué: el informe de cotizaciones muestra el total de las cotizaciones de proyecto a cualquiera con reporting.quotation.read. El resto del módulo Proyectos sólo muestra precios con projects.manage. Cambia la decisión D-16 de https://trello.com/c/WqTDchNn.
> Decisión del owner (2026-12-15): 'Sí, ocultarlos'.
> Cómo (propuesta del agente, no la dijo el owner): sin projects.manage, el informe no incluye las cotizaciones con plan de proyecto (ProjectPlan no nulo), ni en filas ni en totales. Motivo: es lo que ya hacen la lista, el histórico por cliente y el Excel; no cambia la forma de la respuesta; contar sin valor dejaría conteos y montos que no cuadran. Consecuencia: esa persona tampoco las ve contadas.
> Contrato (GET /api/v1/tenants/{tenantId}/reports/quotations y /quotations/summary): mismas rutas, campos, errores y permiso de entrada (reporting.quotation.read). Sólo cambia qué cotizaciones entran. Con projects.manage, todo igual que hoy.
> Verificado en el código (develop, ce1cb8c51): src/Bootstrapper/QuotationsReportSource.cs, FilterQuotations (consulta única de listado y resumen; hoy no distingue las de proyecto). ListQuotationsReport.cs y QuotationsReportSummary.cs (Modules.Reporting.Application): los handlers ya acotan el asesor según permisos; ahí va también este alcance, en el criterio. El copiloto (CopilotReportTools.cs) pasa por las mismas dos queries. Modules.Reporting.Application no referencia Projects ni Quotations: no agregar esa referencia. Quotation.HasProjectPlan está ignorada en EF (QuotationsDbContext): filtrar por la columna mapeada.
> Criterios de aceptación:
> - Con reporting.quotation.read y sin projects.manage, una cotización de proyecto con precio no sale en el listado, ni en total, ni en ninguna parte del resumen (totales, meses, estados, asesores, vigencia, por vencer y período anterior).
> - Con los dos permisos, sale en todo como hoy.
> - Las cotizaciones normales y las de proyecto de noviembre (sin plan) no cambian en ningún caso.
> - El copiloto respeta la misma regla en sus dos herramientas del informe.
> Fuera de esta tarjeta: el total en el negocio de Pipeline, que sigue visible.
> Términos: ninguno. Habilita: ninguna. Decisiones pendientes del owner: ninguna.
> Necesidad: https://trello.com/c/UvP1xZpE. No hay línea Prototipo.

## 1. Qué y por qué

Hoy `GET …/reports/quotations` y `GET …/reports/quotations/summary` cuentan y suman las cotizaciones de proyecto con plan para
cualquiera con `reporting.quotation.read` (D-16 de la rebanada 2 de Proyectos, `2026-12-15-proyectos-cotizacion-alcance-design.md`,
y D-16 de la de precio). El resto de Proyectos muestra precios sólo con `projects.manage`
(`ProjectQuotationAccess.CanSeePricing`). El owner decidió ocultarlos (2026-12-15: «Sí, ocultarlos»). Esta tarjeta cambia esa D-16:
sin `projects.manage`, el informe deja fuera las cotizaciones con plan, en filas y en todo agregado.

Criterios de aceptación (tal cual la tarjeta):

- Con `reporting.quotation.read` y sin `projects.manage`, una cotización de proyecto con precio no sale en el listado, ni en total, ni
  en ninguna parte del resumen (totales, meses, estados, asesores, vigencia, por vencer y período anterior).
- Con los dos permisos, sale en todo como hoy.
- Las cotizaciones normales y las de proyecto de noviembre (sin plan) no cambian en ningún caso.
- El copiloto respeta la misma regla en sus dos herramientas del informe.

Fuera de esta tarjeta: el total en el negocio de Pipeline, que sigue visible.

Necesidad: https://trello.com/c/UvP1xZpE

Prototipo: no hay (la tarjeta no trae línea Prototipo; cambio sin pantalla nueva).

Evidencia: API. La forma del contrato no cambia (mismas rutas, campos, errores y permiso de entrada), pero sí lo que el endpoint
devuelve según los permisos de quien llama, y eso es lo que el owner valida: el mismo resumen pedido sin y con `projects.manage`.

## 2. Diseño

### 2.1 Piezas, capa y patrón

| Pieza | Capa / módulo | Patrón del repo |
|---|---|---|
| `ReportingPermissions.ProjectManage = "projects.manage"` | `Modules.Reporting.Application` | **Literal repetido con prueba de paridad**, como `QuotationsPermissions.ProjectManage` + `ProjectsPermissionsParityTests`. No es un permiso de Reporting: no lleva `PermissionDefinition`, rol ni política (esos son de `ProjectsRegistration`). |
| `ReportingAuthorization.CanSeeProjectPlans(IExecutionContext)` | `Modules.Reporting.Application` | **Alcance por permiso en el handler**, hermano de `ReportingAuthorization.ScopeAdvisorAsync` (decide qué datos entran según quien llama, no la URL). Calco de `ProjectQuotationAccess.CanSeePricing`. |
| `QuotationsReportCriteria.IncludeProjectPlans` (bool, último parámetro posicional, **sin valor por defecto**) | `Modules.Reporting.Application/ReportingFilters.cs` | **Criterio ya resuelto que ve el adaptador** (`ReportFilterMapping.ToCriteria`): el puerto no lee permisos, recibe la decisión hecha. |
| `ToCriteria(this QuotationsReportFilter, TenantCalendar, bool includeProjectPlans)` | `ReportingFilters.cs` | Mismo mapeo de filtro a criterio; el parámetro nuevo es obligatorio para que ningún llamador lo olvide en silencio. |
| `ListQuotationsReportHandler` y `GetQuotationsReportSummaryHandler` | `Modules.Reporting.Application` | El handler fija el alcance **una sola vez, arriba**, como el asesor: la ventana anterior se arma con `criteria with { Period = … }` y hereda el flag sin código extra. |
| `QuotationsReportSource.FilterQuotations` | `src/Bootstrapper` (adaptador de `IQuotationsReportSource`) | **Consulta única de listado y resumen**: `if (!criteria.IncludeProjectPlans) query = query.Where(q => q.ProjectStage == null);`. Listado, totales, meses, estados, asesores, vigencia, por vencer y período anterior salen de esta consulta, así que todos heredan el filtro. |

**El discriminador es `ProjectStage` (columna `project_stage`), no `ProjectPlan`.** La tarjeta dice «ProjectPlan no nulo» y «filtrar por
la columna mapeada». Las dos columnas están mapeadas, pero el repo fija `project_stage` como el discriminador de las cotizaciones con plan:
`Quotation.ProjectStage` («Es el discriminador de las cotizaciones con plan (`project_stage IS NOT NULL`) y lo que filtra la lista. Sólo lo
escribe `AssignProjectPlan`»), `QuotationRepository.FilteredQuery` (`quotation.ProjectStage == null`), `SearchProjectPlansAsync`
(`ProjectStage != null`), `FindHeaderAsync` y `.claude/rules/quotations-pos-catalog.md`. `AssignProjectPlan` escribe `ProjectPlan` y
`ProjectStage` juntos, así que el resultado es el mismo; se usa el espejo porque es una columna `text` comparable (no un `jsonb`) y es la
que usan las demás lecturas. No es un cambio de contrato.

**Precisión sobre «es lo que ya hacen la lista, el histórico por cliente y el Excel»:** esos tres dejan fuera las cotizaciones con plan
**para todos**, tengan o no `projects.manage` (`FilteredQuery` filtra `project_stage IS NULL` sin mirar permisos; las ve la lista de
Proyectos). El informe las deja fuera **sólo** sin `projects.manage`, como pide la tarjeta («Con projects.manage, todo igual que hoy»). El
patrón que se imita es el filtro por el discriminador; la condición por permiso es la de `CanSeePricing`.

Lo que no cambia:

- **Contrato HTTP:** rutas, campos, códigos de error y permiso de entrada (`reporting.quotation.read`), idénticos. `ByStatus` sigue
  trayendo los seis estados aunque alguno quede en cero.
- **Cotizaciones normales y de noviembre:** `Kind = Standard` o `Kind = Project` con `ProjectScope` y `project_stage` nulo entran
  siempre (el filtro mira sólo `project_stage`).
- **Copiloto:** `GetQuotationsSummaryTool` y `ListQuotationsReportTool` despachan las mismas dos queries, y `CopilotToolExecutor` las
  corre con un `DelegatedExecutionContext` que tiene los permisos del miembro. El handler decide con ese contexto; las herramientas no
  se tocan.
- **Módulos:** `Modules.Reporting.Application` sigue sin referenciar Projects ni Quotations (lo verifica `ReportingLayerTests`).

### 2.2 Términos

| Término del glosario | Nombre en código |
|---|---|
| Cotización de proyecto (`Quotation` con `ProjectPlan`) | En el informe: `QuotationsReportCriteria.IncludeProjectPlans`, `ReportingAuthorization.CanSeeProjectPlans`. Discriminador: `Quotation.ProjectStage` / `project_stage`. |
| Líder (`Lead`) | No se toca; en el informe sigue siendo el asesor (`AdvisorId`). |

### 2.3 Alternativas descartadas

- **Camino corto: leer el permiso dentro de `QuotationsReportSource` inyectando `IExecutionContext`.** Rompe el patrón: el adaptador
  recibe criterios ya resueltos y la autorización vive en el handler (`ReportingAuthorization`). Además dejaría el alcance fuera de las
  pruebas unitarias del handler.
- **Usar `QuotationsPermissions.ProjectManage` o `ProjectsPermissions.Manage` desde Reporting.** Exige referenciar Quotations o Projects
  desde `Modules.Reporting.Application`, prohibido por la tarjeta y por `ReportingLayerTests`.
- **Contar las de proyecto sin monto (conteo sí, total no).** Descartado por la tarjeta: conteos y montos que no cuadran, y obligaría a
  la pantalla a explicar la diferencia (regla BFF «un total que no cierra se explica con un campo»; aquí no se agrega campo).
- **Agregar el flag a `QuotationsReportFilter`.** El filtro es la entrada de la URL; un campo ahí invitaría a que el endpoint lo llene
  (mismo motivo por el que `ScopeAdvisorAsync` ignora el `advisorId` de quien no tiene `all_advisors`).
- **Valor por defecto en `IncludeProjectPlans` o en `ToCriteria`.** Un default haría que un llamador nuevo decidiera sin saberlo; sin
  default el compilador obliga a decidir.
- **Filtrar por `ProjectPlan != null` (la columna `jsonb`).** Funciona igual, pero se aparta del discriminador que usa todo el resto
  del repo (ver 2.1).

## 3. Código a imitar

| Pieza nueva | Archivo del repo que hace lo mismo |
|---|---|
| `ReportingPermissions.ProjectManage` (literal repetido) | `src/Modules/Quotations/Modules.Quotations.Application/QuotationsPermissions.cs` (`ProjectManage` y su doc) |
| Prueba de paridad del literal | `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectsPermissionsParityTests.cs` |
| `ReportingAuthorization.CanSeeProjectPlans` | `src/Modules/Quotations/Modules.Quotations.Application/ProjectQuotationAccess.cs` (`CanSeePricing`) y `ReportingAuthorization.ScopeAdvisorAsync` |
| Flag en el criterio y en `ToCriteria` | `src/Modules/Reporting/Modules.Reporting.Application/ReportingFilters.cs` (`PriceChangeReportCriteria`, `ReportFilterMapping`) |
| Filtro por discriminador en la consulta | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationRepository.cs` (`FilteredQuery`, `ProjectStage == null`) |
| Pruebas del handler con el criterio que llega al origen | `tests/Modules/Reporting/Modules.Reporting.UnitTests/AdvisorScopeHandlerTests.cs` |
| Prueba del copiloto con permisos del miembro | `tests/Bootstrapper/Bootstrapper.UnitTests/CopilotToolExecutorTests.cs` (`Services()`, `MemberPermissions`, `TheDispatchedQueryRunsAsTheMemberAndNeverAsTheServicePrincipal`) |
| Siembra por SQL de un estado de proyecto + evidencia | `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/QuotationsReportSummaryApiTests.cs` (`AnApprovedQuotationSeededBySqlCountsInItsSlice`, `ApiEvidence.WriteAsync`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: aislamiento de tenant en doble capa (no cambia: `EnsureAuthorized` sigue primero); BFF, el
  motivo de una decisión de forma va escrito en el DTO; «No inventar» (el permiso es el literal que ya existe, `projects.manage`).
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; commits convencionales con `Session:` y `Co-Authored-By:`; comprobar la rama
  antes de commitear; editar `.cs` con la herramienta de edición, nunca con `Set-Content`.
- `CLAUDE.md` § Gotchas generales: un subagente en un worktree usa rutas absolutas y `Set-Location` al worktree; `dotnet build | tail`
  no sirve como señal; `Api.exe` corriendo bloquea las pruebas de integración.
- `CLAUDE.md` § Verificación y § Ejecución de planes por bloques: el implementador corre unitarias e integración filtrada por nombre;
  el gate (`.\scripts\test-feature.ps1`) lo corre la sesión que cierra la rama.
- `.claude/rules/quotations-pos-catalog.md`: «un lector nuevo de la lista, el histórico o el Excel filtra `project_stage IS NULL`» y «Un
  lector de `quotations.quotations` por SQL crudo (informes …) cuenta también las de plan: decide si eso es lo que quiere (el informe de
  cotizaciones las cuenta a propósito)». Esta tarjeta cambia esa última frase: se corrige en el mismo cambio (paso 5).
- `.claude/rules/ai-copiloto.md`: «Las herramientas del copiloto sólo despachan consultas, y la misma del endpoint» y «Sólo
  `CopilotToolExecutor` crea un `DelegatedExecutionContext`»: por eso la regla vive en el handler y las herramientas no cambian.
- `.claude/rules/pruebas-y-entorno-local.md`: lógica nueva en `*.UnitTests`; el stub concede sólo permisos de tenancy, cada permiso va en
  `X-Permissions` (`RegisterTenantAsync(factory, permissions)`); `ReportingApiHarness` siembra por los endpoints reales de Quotations.
- `.claude/rules/sql-entre-modulos.md` (cubre `src/Bootstrapper/**`): `QuotationsReportSource` lee por EF con el `QuotationsDbContext`,
  no por SQL crudo; el filtro usa la propiedad mapeada `ProjectStage`, no un nombre de columna en texto. No se agrega entrada a esa regla.
- `tests/ArchitectureTests/ArchitectureTests/ReportingLayerTests.cs`: Reporting.Application no referencia otros módulos; no se toca.

## 5. Archivos

Producción:

- `src/Modules/Reporting/Modules.Reporting.Application/ReportingPermissions.cs`: constante `ProjectManage = "projects.manage"` con su
  doc (literal repetido de `ProjectsPermissions.Manage`, sin registros propios; la amarra la prueba de paridad).
- `src/Modules/Reporting/Modules.Reporting.Application/ReportingAuthorization.cs`: `CanSeeProjectPlans(IExecutionContext)`.
- `src/Modules/Reporting/Modules.Reporting.Application/ReportingFilters.cs`: `QuotationsReportCriteria.IncludeProjectPlans` y el
  parámetro `includeProjectPlans` de `ToCriteria(QuotationsReportFilter, …)`.
- `src/Modules/Reporting/Modules.Reporting.Application/ListQuotationsReport.cs`: el handler pasa `CanSeeProjectPlans`; doc del alcance.
- `src/Modules/Reporting/Modules.Reporting.Application/QuotationsReportSummary.cs`: ídem en el resumen (las dos ventanas); doc en
  `QuotationsReportSummaryDto` de por qué faltan las de proyecto sin `projects.manage`.
- `src/Bootstrapper/QuotationsReportSource.cs`: `FilterQuotations` excluye `ProjectStage != null` cuando `!criteria.IncludeProjectPlans`;
  doc de la clase y del método.

Pruebas:

- `tests/Bootstrapper/Bootstrapper.UnitTests/ProjectsPermissionsParityTests.cs`: `ReportingRepeatsTheProjectsManageLiteral`.
- `tests/Modules/Reporting/Modules.Reporting.UnitTests/ProjectPlanScopeHandlerTests.cs` (nuevo): el alcance en los dos handlers.
- `tests/Bootstrapper/Bootstrapper.UnitTests/CopilotQuotationsReportScopeTests.cs` (nuevo): las dos herramientas del copiloto, por el
  ejecutor real y los handlers reales.
- `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/QuotationsReportProjectPlansApiTests.cs` (nuevo): listado y resumen
  contra la base migrada, sin y con `projects.manage`, con la evidencia.

Documentación:

- `.claude/rules/quotations-pos-catalog.md`: la frase del informe (línea «el informe de cotizaciones las cuenta a propósito») pasa a
  «el informe de cotizaciones las cuenta sólo para quien tiene `projects.manage` (tarjeta 518, `QuotationsReportCriteria.IncludeProjectPlans`)».

No se tocan: `CopilotReportTools.cs`, los endpoints de `ReportingEndpoints`, `docs/estado.md` (se actualiza en `develop` al mergear).

## 6. Pasos

Un solo bloque, un implementador, un commit por paso. Rutas absolutas del worktree
`C:\Users\andre\OneDrive\Documentos2\repositories\QCode\templates\qep\qep-backend-worktrees\report-hides-project-prices`.

### Paso 1. El literal `projects.manage` en Reporting

1. **Prueba primero:** en `ProjectsPermissionsParityTests` agrega

   ```csharp
   [Fact]
   public void ReportingRepeatsTheProjectsManageLiteral() =>
       Assert.Equal(ProjectsPermissions.Manage, ReportingPermissions.ProjectManage);
   ```

   (con `using Modules.Reporting.Application;`). Afirma que el literal de Reporting es el de Projects: si Projects lo renombra, el
   informe dejaría de ver las de proyecto a todos sin error.
   **RED:** `dotnet build tests/Bootstrapper/Bootstrapper.UnitTests` falla con `CS0117` (`ReportingPermissions` no contiene
   `ProjectManage`). La evidencia es la salida del build, sin contenedores.
2. **Cambio:** en `ReportingPermissions` agrega

   ```csharp
   /// <summary>Tarjeta 518: ver en el informe de cotizaciones las de proyecto con plan. Es el literal de
   /// <c>ProjectsPermissions.Manage</c>, repetido porque Reporting no referencia Projects (precedente:
   /// <c>QuotationsPermissions.ProjectManage</c>). No es un permiso de Reporting: no lleva definición, rol ni política acá;
   /// los tiene <c>ProjectsRegistration</c>. Lo amarra <c>ProjectsPermissionsParityTests</c>.</summary>
   public const string ProjectManage = "projects.manage";
   ```

   y aclara en el `<summary>` de la clase que la regla de los tres registros es para los `reporting.*`.
   **GREEN:** `dotnet test tests/Bootstrapper/Bootstrapper.UnitTests --filter "FullyQualifiedName~ProjectsPermissionsParityTests"`.
3. Commit: `feat(reporting): repeat the projects.manage literal for the quotations report`.

### Paso 2. El handler decide el alcance (listado, resumen y copiloto)

1. **Pruebas primero** (las dos clases, antes de tocar producción):

   `tests/Modules/Reporting/Modules.Reporting.UnitTests/ProjectPlanScopeHandlerTests.cs`, con los dobles de `ReportingTestDoubles`
   (`FakeQuotationsReportSource`, `FakeExecutionContext`, `FakeMembershipDirectory`, `FixedTenantClock`) y la forma de
   `AdvisorScopeHandlerTests`. Todas con `ReportingPermissions.AllAdvisorsRead` para aislar el alcance de proyecto del de asesor:

   - `QuotationsListingWithoutProjectsManageLeavesOutPlanQuotations`: contexto con `QuotationRead` + `AllAdvisorsRead`; afirma
     `source.LastCriteria!.IncludeProjectPlans == false`.
   - `QuotationsListingWithProjectsManageIncludesPlanQuotations`: con `QuotationRead` + `AllAdvisorsRead` + `ProjectManage`; afirma
     `true`.
   - `QuotationsSummaryWithoutProjectsManageLeavesThemOutOfTheRangeAndThePrecedingWindow`: filtro con `From = 2026-01-01`,
     `To = 2026-01-31` (hay ventana anterior); afirma `source.SummarizedCriteria.Count == 2` y las dos con `IncludeProjectPlans == false`.
   - `QuotationsSummaryWithProjectsManageIncludesThemInBothWindows`: mismo filtro con `ProjectManage`; las dos con `true`.
   - `ProjectsManageAloneDoesNotOpenTheReport`: contexto con sólo `ProjectManage` (sin `QuotationRead`); el resumen tira
     `RequestForbiddenException` con `Code == "authorization.denied"` y `source.SummarizedCriteria` queda vacía (el permiso nuevo no es
     de entrada).

   `tests/Bootstrapper/Bootstrapper.UnitTests/CopilotQuotationsReportScopeTests.cs`, armado como `CopilotToolExecutorTests.Services()`:
   `IAuthorizationService` doble con los permisos que fija la prueba, `ITenantModules` con todos los módulos, `AddQepExecutionContext()`,
   `RequestDispatcher` real, y registrados los handlers reales `ListQuotationsReportHandler` y `GetQuotationsReportSummaryHandler` con
   `QuotationsReportFilterValidator` real y dobles locales de los bordes: un `IQuotationsReportSource` que recuerda los criterios
   (devuelve página vacía y un `QuotationsReportAggregate` vacío), un `ITenantClock` fijo y un `IMembershipDirectory` con membresía
   activa. Las herramientas son las reales: `CopilotReportTools.All()` filtradas por nombre.

   - `TheCopilotQuotationsListLeavesOutPlanQuotationsWithoutProjectsManage`: permisos `reporting.quotation.read` +
     `reporting.all_advisors.read`; ejecuta `list_quotations_report` con `{}`; afirma resultado sin error y el criterio recibido con
     `IncludeProjectPlans == false`.
   - `TheCopilotQuotationsSummaryLeavesOutPlanQuotationsWithoutProjectsManage`: igual con `get_quotations_summary` y
     `{"from":"2026-01-01","to":"2026-01-31"}`; las dos consultas al origen con `false`.
   - `TheCopilotQuotationsToolsIncludePlanQuotationsWithProjectsManage` (`[Theory]` con los dos nombres): con `projects.manage`
     además; todo criterio recibido con `true`.

   **RED:** `dotnet build` de `Modules.Reporting.UnitTests` y de `Bootstrapper.UnitTests` falla con `CS1061`
   (`QuotationsReportCriteria` no contiene `IncludeProjectPlans`).
2. **Cambio:**

   - `ReportingFilters.cs`:

     ```csharp
     public sealed record QuotationsReportCriteria(
         Guid TenantId,
         ReportPeriod Period,
         Guid? AdvisorId,
         Guid? ClientId,
         QuotationStatusFilter? Status,
         bool IncludeProjectPlans);

     public static QuotationsReportCriteria ToCriteria(
         this QuotationsReportFilter filter, TenantCalendar calendar, bool includeProjectPlans) => new(…, includeProjectPlans);
     ```

     con doc en `IncludeProjectPlans`: «Falso deja fuera las cotizaciones con plan (`project_stage` no nulo) del listado y de todo
     agregado; lo decide el handler con `ReportingAuthorization.CanSeeProjectPlans`, nunca la URL (tarjeta 518)».
   - `ReportingAuthorization.cs`:

     ```csharp
     /// <summary>Tarjeta 518: las cotizaciones con plan llevan tarifas y precios que el módulo Proyectos sólo muestra a quien
     /// gestiona. Sin <see cref="ReportingPermissions.ProjectManage"/> el informe de cotizaciones no las trae, ni en filas ni en
     /// totales: contarlas sin monto dejaría conteos y montos que no cuadran. Calco de <c>ProjectQuotationAccess.CanSeePricing</c>.
     /// Corre después de <see cref="EnsureAuthorized"/>.</summary>
     public static bool CanSeeProjectPlans(IExecutionContext executionContext) =>
         executionContext.HasPermission(ReportingPermissions.ProjectManage);
     ```
   - `ListQuotationsReport.cs`: `filter.ToCriteria(calendar, ReportingAuthorization.CanSeeProjectPlans(executionContext))`.
   - `QuotationsReportSummary.cs`: `var criteria = filter.ToCriteria(calendar, ReportingAuthorization.CanSeeProjectPlans(executionContext));`
     (la ventana anterior ya usa `criteria with { Period = … }` y lo hereda; actualiza el comentario que hoy dice «asesor, cliente y
     estado viajen igual» para nombrar también el alcance de proyecto). En el `<summary>` de `QuotationsReportSummaryDto` agrega un
     `<para>`: sin `projects.manage` las cotizaciones con plan no entran en ningún número del resumen, y por eso los conteos y montos
     cuadran entre sí y con el listado.

   **GREEN:** `dotnet test tests/Modules/Reporting/Modules.Reporting.UnitTests --filter "FullyQualifiedName~ProjectPlanScopeHandlerTests"`
   y `dotnet test tests/Bootstrapper/Bootstrapper.UnitTests --filter "FullyQualifiedName~CopilotQuotationsReportScopeTests"`. Al cerrar
   el paso, las unitarias completas de `Modules.Reporting.UnitTests` y `Bootstrapper.UnitTests` (los demás tests compilan sin cambios:
   ninguno construye `QuotationsReportCriteria` a mano).
3. Commit: `feat(reporting): scope the quotations report to project plans by projects.manage`.

### Paso 3. La consulta del informe filtra las de proyecto

1. **Prueba primero:** `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/QuotationsReportProjectPlansApiTests.cs`, con
   `ReportingApiHarness` (`StartDatabaseAsync`, `RegisterTenantAsync`, `CreateActiveCustomerAsync`, `CreateProductAsync`,
   `CreateSentQuotationAsync`, `TodayInBogota`, `ReportsUrl`) y los DTO de prueba que ya usan `QuotationsReportSummaryApiTests`
   (`QuotationsReportSummary`, `ReportPageDto<QuotationsReportItem>`, `MoneyAmount`).

   Siembra común (helper privado `SeedAsync(factory, database, client, tenantId)`), cuatro cotizaciones enviadas del mismo cliente y
   producto, todas del dueño del tenant:

   - `standard`: normal, `validUntil = TodayInBogota().AddDays(3)`.
   - `november`: igual, y luego `UPDATE quotations.quotations SET kind = 'Project' WHERE id = @id` (de noviembre: tipo proyecto, sin
     plan, `project_stage` nulo).
   - `plan`: igual, y luego `UPDATE quotations.quotations SET kind = 'Project', project_stage = 'Ready', project_name = 'Portal de
     prueba' WHERE id = @id` (con plan y con precio: etapa `Ready`).
   - `previousPlan`: igual que `plan`, y además `created_at` movido a `TodayInBogota().AddDays(-10)` a las 12:00 de Bogotá (cae en la
     ventana anterior de un rango de 7 días).

   Cada `UPDATE` afirma `1` fila afectada. Por qué SQL y no la API de Proyectos: los helpers que crean una cotización con plan y precio
   viven en `Modules.Quotations.IntegrationTests` y el informe sólo lee el discriminador `project_stage`; mismo precedente que
   `AnApprovedQuotationSeededBySqlCountsInItsSlice`. El rango de las dos pruebas es `from = TodayInBogota().AddDays(-6)`,
   `to = TodayInBogota()`.

   - `WithoutProjectsManagePlanQuotationsAreLeftOutOfTheListAndEveryPartOfTheSummary`: tenant con `ManagerPermissions` (tiene
     `reporting.quotation.read` y `all_advisors`, no `projects.manage`). Pide el resumen con `HttpRequestMessage` y escribe la evidencia
     con `ApiEvidence.WriteAsync("quotations_report_summary_without_projects_manage.json", request, null, response)`; pide el listado
     del mismo rango. Afirma, con los valores que devolvió la siembra (`standard.Total`, `november.Total`):
     - listado: `Total == 2` e ids `{standard, november}` (sin `plan`);
     - `QuotationCount == 2`; `Totals == [COP, standard.Total + november.Total]` (y lo mismo en `Subtotals` y `TaxAmounts` con sus
       valores);
     - `Monthly`: la suma de `Count` es 2 y la suma de sus totales COP es la misma de `Totals`;
     - `ByStatus`: seis partes, `Sent` con `Count == 2` y ese total;
     - `ByAdvisor`: una entrada con `Count == 2`;
     - `Validity.WithinSevenDays.Count == 2`;
     - `Expiring`: ids `{standard, november}`, sin `plan`;
     - `Previous.QuotationCount == 0` y `Previous.Totals` vacío (la `previousPlan` no cuenta).
   - `WithProjectsManagePlanQuotationsCountEverywhereAsBefore`: tenant con `[.. ManagerPermissions, QuotationsPermissions.ProjectManage]`.
     Evidencia `quotations_report_summary_with_projects_manage.json`. Afirma: listado `Total == 3` con `plan`; `QuotationCount == 3`;
     `Totals` = suma de las tres; `Sent.Count == 3`; `ByAdvisor` con `Count == 3`; `WithinSevenDays.Count == 3`; `Expiring` contiene
     `plan`; `Previous.QuotationCount == 1` con el total de `previousPlan`.

   **RED:** `dotnet test tests/Modules/Reporting/Modules.Reporting.IntegrationTests --filter "FullyQualifiedName~QuotationsReportProjectPlansApiTests"`
   (Kiri en Windows: `-e DOCKER_HOST=npipe://./pipe/kiri`). La primera falla por aserción (`Total` 3 en vez de 2: hoy el informe las
   cuenta); la segunda pasa ya (documenta que con el permiso nada cambia). Antes de correr, mira que no haya otra corrida de integración
   (`Get-Process testhost, dotnet -ErrorAction SilentlyContinue`).
2. **Cambio:** en `QuotationsReportSource.FilterQuotations`, después del filtro de estado:

   ```csharp
   // Tarjeta 518: sin projects.manage no entran las cotizaciones con plan, en ningún número. project_stage es el discriminador
   // (Quotation.ProjectStage); las normales y las de noviembre lo tienen nulo y no cambian.
   if (!criteria.IncludeProjectPlans)
   {
       query = query.Where(quotation => quotation.ProjectStage == null);
   }
   ```

   y en el `<summary>` de `FilterQuotations` nombra que listado y resumen heredan también este alcance.
   **GREEN:** el mismo filtro de la clase, las dos en verde. Al cerrar el paso, una vez, la clase vecina
   `QuotationsReportSummaryApiTests` filtrada por clase (comprueba que las normales no cambian).
3. Commit: `feat(reporting): leave project plan quotations out of the report without projects.manage`.

### Paso 4. La regla del módulo

1. Sin prueba (es documentación): en `.claude/rules/quotations-pos-catalog.md`, la frase «el informe de cotizaciones las cuenta a
   propósito» pasa a decir que el informe las cuenta sólo para quien tiene `projects.manage` (tarjeta 518): el handler lo decide con
   `ReportingAuthorization.CanSeeProjectPlans` y `QuotationsReportSource.FilterQuotations` filtra `project_stage IS NULL`; lo amarran
   `ProjectPlanScopeHandlerTests` y `QuotationsReportProjectPlansApiTests`.
2. Commit: `docs: record that the quotations report hides project plans without projects.manage`.

### Cobertura de los criterios

| Criterio | Pruebas |
|---|---|
| Sin `projects.manage`, la de proyecto no sale en listado ni en ninguna parte del resumen (incl. período anterior) | `WithoutProjectsManagePlanQuotationsAreLeftOutOfTheListAndEveryPartOfTheSummary`; `QuotationsListingWithoutProjectsManageLeavesOutPlanQuotations`; `QuotationsSummaryWithoutProjectsManageLeavesThemOutOfTheRangeAndThePrecedingWindow` |
| Con los dos permisos, sale en todo como hoy | `WithProjectsManagePlanQuotationsCountEverywhereAsBefore`; `QuotationsListingWithProjectsManageIncludesPlanQuotations`; `QuotationsSummaryWithProjectsManageIncludesThemInBothWindows` |
| Normales y de noviembre no cambian | `standard` y `november` presentes en las dos pruebas de integración; `QuotationsReportSummaryApiTests` sigue verde |
| El copiloto respeta la regla en sus dos herramientas | `CopilotQuotationsReportScopeTests` (las tres) |
| El permiso de entrada no cambia | `ProjectsManageAloneDoesNotOpenTheReport`; las 403 existentes de `QuotationsReportSummaryApiTests` |

### Evidencia

| Archivo | Prueba que lo deja en `TestResults/evidencia` |
|---|---|
| `quotations_report_summary_without_projects_manage.json` | `QuotationsReportProjectPlansApiTests.WithoutProjectsManagePlanQuotationsAreLeftOutOfTheListAndEveryPartOfTheSummary` |
| `quotations_report_summary_with_projects_manage.json` | `QuotationsReportProjectPlansApiTests.WithProjectsManagePlanQuotationsCountEverywhereAsBefore` |

Los dos los escribe `tests/Shared/ApiEvidence.WriteAsync`, que ya cumple el contrato de `docs/evidencia.md` del plugin
(`prueba`, `peticion` con `metodo`, `ruta`, `cabeceras` de la lista permitida y `cuerpo`, `respuesta` con `status`, `cabeceras` y
`cuerpo`) y busca la raíz del worktree. Datos sólo de seed: tenant, cliente, producto y cotizaciones creados por el harness, correo
`owner-<guid>@example.com`, nombre de proyecto «Portal de prueba».

## 7. Atajos prohibidos

- Leer el permiso dentro de `QuotationsReportSource` o inyectar `IExecutionContext` en el adaptador: la decisión es del handler.
- Referenciar Projects o Quotations desde `Modules.Reporting.Application` para usar su constante.
- Poner un valor por defecto a `IncludeProjectPlans` o a `includeProjectPlans` en `ToCriteria`.
- Filtrar sólo en el listado o sólo en el resumen, o filtrar en `SummarizeAsync` pieza por pieza: el filtro va en `FilterQuotations`,
  la consulta única.
- Tocar `CopilotReportTools.cs` para filtrar en la herramienta: las herramientas despachan la misma query del endpoint.
- Contar las de proyecto sin monto, o agregar un campo nuevo al DTO: cambia el contrato y la tarjeta lo descarta.
- Una prueba que simule el handler o el despachador del copiloto en vez de usar los reales, o que sólo afirme el status HTTP.
- Afirmar totales calculados con la misma consulta del código: los esperados salen de los `Total` que devolvió la siembra por la API.
- Evidencia tomada a mano.
- Datos reales en una captura o `.json`: sólo datos de seed.
- Editar `docs/estado.md` en la rama.

## 8. Lo que queda al criterio del implementador

- La redacción exacta de los comentarios y `<summary>` (en español, tuteando), siempre que digan el motivo y la tarjeta.
- Si los dobles locales de `CopilotQuotationsReportScopeTests` van como clases privadas del archivo o en un archivo de dobles del mismo
  proyecto (no se comparten con `Modules.Reporting.UnitTests`, que es otro proyecto).
- Cómo arma el `created_at` de `previousPlan` (`DateTimeOffset` a mediodía de Bogotá u otra hora segura dentro del día −10), y si el
  helper de siembra vive en la clase de prueba o en `ReportingApiHarness`.
- Afirmaciones adicionales sobre `FreightSubtotals`/`FreightTaxAmounts` si las siembras traen flete.
