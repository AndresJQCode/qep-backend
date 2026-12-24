# 670 — Proyectos: la fase opcional agregada suma un hito al plan de pagos

- Tarjeta: 670. Rebanada 17 de 21. Quinta del lote 725, 662, 664, 668, **670**, 672, 673, 676.
- Rama: `feature/project-billing-lot-662`, desde `develop` `b97d86ca9`.

En las rutas de este documento, `P` es `src/Modules/Projects/Modules.Projects`, `T` es `tests/Modules/Projects/Modules.Projects`, `Q` es
`src/Modules/Quotations/Modules.Quotations` y `QT` es `tests/Modules/Quotations/Modules.Quotations`.

## 1. Qué y por qué

Hoy se puede agregar después una fase opcional al tablero, pero su valor no entra a ningún cobro. Ahora suma un hito.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa 15 (Cobros). El diálogo «Agregar fase opcional» ya existe.
Necesidad: https://trello.com/c/fU1UAO7s
Pedido del owner (literal): «agrupa todas las tarjetas que puedas trabajar en esta sesion y así correr un solo gate»
Evidencia: ninguna

Criterios de aceptación (copiados de la tarjeta; el número es para citarlos):

- (CA-1) Con hitos de 5 y 5 y una fase de 2, el plan queda en 5, 5 y 2.
- (CA-2) Ningún monto ya aprobado se mueve; con `RecalculatePercentages` sólo cambian los porcentajes que se muestran, y suman 100 %.
- (CA-3) El hito nuevo lleva el IVA de los ítems de la fase.
- (CA-4) El frontend viejo, sin cuerpo, sigue funcionando y agrega el hito como monto fijo.
- (CA-5) Una fase agregada antes de este cambio: el spec dice qué pasa con ella y lo registra al cerrar. No se inventa un cobro sin que alguien lo marque.
- (CA-6) En un proyecto por lo ejecutado no se crea hito.

Fuera de esta rebanada: el cobro fuera del alcance (668). Atajos aprobados por el owner: ninguno.

## 2. Diseño

### 2.1 Términos

La tarjeta no trae términos. Se usan los de `docs/glosario.md`: **Hito** (`ProjectMilestone`), **Cobro** (`ProjectCharge`), **Por lo ejecutado**
(`Executed`). En este documento, «hito agregado» es el que nace al agregar la fase, y «hito aprobado» el que la cotización congeló.

### 2.2 Lo verificado en el código

- `AddProjectOptionalPhaseHandler` crea la épica y las historias, marca la fase como aceptada en `Project.QuotedScope` (sin precios) y no toca el cobro.
- El plan sale de `ProjectApproval.Milestones` por `IProjectsBillingPlanSource`. La aprobación **no** congeló el valor de las fases que el cliente
  rechazó, pero la cotización aprobada conserva `ProjectPlan` y `ProjectPricing`, que ya no se pueden editar. De ahí sale el monto sin inventarlo.
- Al aprobar, una fase opcional aceptada ya lleva un hito `PhaseDelivery`, con su `PhaseId`, sin fecha y por monto. El hito agregado imita eso.
- `ProjectAdvanceReader.ListWaitingAsync` y `ProjectDueMilestoneReader` leen `IProjectsBillingPlanSource` directamente; todos los demás usan `ProjectBillingPlanReader`.
- Los ids de los hitos aprobados los manda el cliente HTTP (`ProjectPricingApplication`), y nada impide que uno sea igual al id de una fase.
- Una cotización con precio global no puede tener fases opcionales (`ProjectPlanPricer`): siempre es precio por fase, y los valores de los ítems suman el de la fase.
- Los cobros se buscan por proyecto e hito, y `project_charges.milestone_id` no tiene FK: un hito agregado se cobra, se anula y se paga igual.
- `main` no tiene el módulo Proyectos (comprobado en `origin/main` `d8fe6aed6`). No hay fases agregadas en producción.
- El frontend llama hoy la ruta con `If-Match` y sin cuerpo.

### 2.3 Piezas

| Pieza | Capa | Qué hace |
| --- | --- | --- |
| `ProjectMilestoneAllocation.OptionalPhase` | `Q.Domain` | Función pura: base, gravado, exento e IVA de una fase opcional. |
| `Quotation.PendingOptionalPhaseAmount` | `Q.Domain` | La llama con el plan, el precio y la regla de IVA congelados. |
| `IProjectsBillingPlanSource.FindOptionalPhaseAsync` | Puerto en `P.Application`, adaptador en Bootstrapper | Proyecta ese monto. No calcula. |
| `ProjectAddedMilestone`, `OptionalPhasePaymentPlan` | `P.Domain` | El hito agregado con sus montos congelados y cómo se sumó. |
| `IProjectAddedMilestoneRepository` | Puerto en `P.Application`, adaptador en `P.Infrastructure` | Alta y lectura por proyectos. |
| `ProjectBillingPlanReader` (crece) | `P.Application` | **El único sitio donde el hito agregado se une al plan.** |
| `AddProjectOptionalPhaseHandler` (crece) | `P.Application` | Crea el hito en el mismo `SaveChanges` que la fase. |
| Migración `AddProjectAddedMilestones` | `P.Infrastructure` | Una tabla. |

El monto se congela al agregar y no se vuelve a calcular. `ProjectAddedMilestone` vive fuera del agregado `Project`, como `ProjectAdvanceWaiver`: el
proyecto y su alcance siguen sin tener dónde guardar dinero, y el tablero no lo carga.

### 2.4 El monto y su IVA (CA-3)

```csharp
// Q.Domain/ProjectMilestoneAllocation.cs — reusa OptionalOf y RateOf; ArgumentException si la fase no existe o no es opcional
public static ProjectMilestoneAmount OptionalPhase(ProjectPlan plan, ProjectPricing pricing, Guid phaseId, bool itemizesVat);

// Q.Domain/Quotation.cs — null si no hay aprobación, la fase no existe, no es opcional o el cliente ya la aceptó al aprobar
public ProjectMilestoneAmount? PendingOptionalPhaseAmount(Guid phaseId);

// P.Application/ProjectsPorts.cs, en IProjectsBillingPlanSource
Task<ProjectsBillingAmounts?> FindOptionalPhaseAsync(Guid tenantId, Guid quotationId, Guid phaseId, CancellationToken ct);
```

- La base es la suma de los valores de los ítems. Cada ítem usa la tasa de su tipo de servicio congelado, o la del tipo por defecto; sin tipo, o con tasa 0, es exento.
- El IVA se redondea al centavo **una vez por tasa**, sobre la suma de sus bases (`TaxOf`), no por ítem. Ejemplo: dos ítems de 100,03 al 19 % y uno
  exento de 50 dan base 250,06, gravado 200,06, exento 50 e IVA 38,01 (por ítem daría 38,02).
- Si la cotización no discrimina IVA (empresa que no cobra IVA, o moneda distinta de la del país), todo es exento y el IVA es 0: lo decide `Quotation.ItemizesVat`, que no se copia.
- La moneda es la de la cotización. No se guarda en el hito: el plan tiene una sola, y una segunda copia sólo podría desviarse.
- Una fase que vale 0 crea un hito de 0, como al aprobar.

El adaptador carga la cotización sin rastreo, filtrada por tenant y `DeletedAt == null`, y llama al método del agregado. La cotización no se escribe.

### 2.5 El hito agregado

```csharp
// P.Domain/ProjectAddedMilestone.cs
public enum OptionalPhasePaymentPlan { RecalculatePercentages, FixedAmount }

public sealed class ProjectAddedMilestone
{
    // Id, TenantId, ProjectId, PhaseId, Name, PaymentPlan, Base, TaxableBase, ExemptBase, TaxAmount, CreatedAt; sin setters públicos ni mutaciones
    public static ProjectAddedMilestone Create(
        Guid tenantId, Guid projectId, Guid phaseId, string name, OptionalPhasePaymentPlan paymentPlan, ProjectChargeAmounts amounts, DateTimeOffset now);
}
```

`Create` rechaza (`ArgumentException`) un nombre vacío o de más de 200 caracteres, un monto negativo y una base distinta de gravado + exento.

- **Id:** propio (`Guid.CreateVersion7()`), no el de la fase. Un id de hito aprobado puede coincidir con el de una fase, y entonces el hito nuevo mostraría el cobro del otro.
- **Disparador:** `PhaseDelivery`, con `PhaseId` y sin fecha. Nunca `Approval` (no es anticipo: no bloquea «En progreso» ni entra en `advance`) ni
  `Date` (el proceso por fecha no lo cobra solo). Alguien lo marca a mano. No se guarda en la tabla: es el mismo para todos.
- **Nombre:** el de la fase, que ya cabe en el concepto del cobro (200).

### 2.6 Dónde se une al plan

`ProjectBillingPlanReader` pasa a ser el único consumidor de `IProjectsBillingPlanSource` en Proyectos y suma `IProjectAddedMilestoneRepository`, **sin
valor por defecto**: uno nulo escondería los hitos en silencio.

```csharp
public Task<ProjectsBillingPlan> ReadAsync(Guid tenantId, Project project, CancellationToken ct);                       // ya existe
public Task<IReadOnlyDictionary<Guid, ProjectsBillingPlan>> ReadManyAsync(
    Guid tenantId, IReadOnlyCollection<ProjectBillingRef> projects, CancellationToken ct);                              // ya existe
// null si el proyecto está en blanco o es Executed: no hay hito que crear. Un proyecto Fixed sin monto lanza, como NoPlan.
public Task<ProjectsBillingAmounts?> PriceOptionalPhaseAsync(Guid tenantId, Project project, Guid phaseId, CancellationToken ct);

public interface IProjectAddedMilestoneRepository
{
    void Add(ProjectAddedMilestone milestone);
    // Sin seguimiento, en una sola consulta, por CreatedAt e Id.
    Task<IReadOnlyList<ProjectAddedMilestone>> ListByProjectsAsync(Guid tenantId, IReadOnlyCollection<Guid> projectIds, CancellationToken ct);
}
```

La unión es una función pura, `ProjectAddedMilestonePlan.Merge(plan, added)`: los aprobados primero, en su orden, y los agregados después. Las dos lecturas la
usan. Sólo se consulta la tabla para proyectos `Fixed`; si no hay ninguno, no hay consulta. En lote es una sola consulta más, nunca una por proyecto.

| Lector | Cómo lo ve |
| --- | --- |
| `GET …/billing` y su `PUT …/billing/settings` | Un elemento más en `milestones[]`; `agreed` y `pending` suben por su base |
| Marcar, anular el hito, prefactura, factura y pago | Lo encuentran en `plan.Milestones`; sin código nuevo |
| Órdenes de compra (664) | Igual: su id sirve en `milestoneIds` |
| Hitos por fecha | `ProjectDueMilestoneReader` pasa a `ReadManyAsync`. Nunca vence: no lleva fecha |
| Anticipo pendiente (tablero y lista) | `ProjectAdvanceReader.ListWaitingAsync` pasa a `ReadManyAsync` y pierde el puerto directo. No es anticipo |
| Informe de ventas (666) | Lee cobros; entra cuando el suyo se factura |
| Tablero | Sin dinero, como hoy: ni el hito ni su monto viajan |

Al pasar por `ReadManyAsync`, el proyecto cotizado sin plan legible lo registra ese lector, una vez; `ProjectDueMilestoneReader` quita su `LogNoPlan` y su
`ILogger`. La lista de proyectos sólo pide el plan de los que tienen cotización, para no leer la moneda de la empresa sin necesidad.

### 2.7 Los porcentajes (CA-2)

Los montos no cambian en ningún caso. Lo que cambia es `percent`, que se calcula al leer:

- **Sin ningún hito agregado con `RecalculatePercentages`:** los aprobados muestran su porcentaje acordado, como hoy, y los agregados `null`.
- **Con al menos uno:** cada hito aprobado y cada agregado con `RecalculatePercentages` muestra su parte de la suma de las bases de ese grupo, con
  `CentDistribution.Distribute(100m, bases)`: dos decimales y suma exacta de 100. Un hito aprobado por monto también lo muestra: lo pidió quien recalculó.
- **Un agregado con `FixedAmount`** siempre muestra `null` y queda fuera de esa suma, sin importar el orden en que se agregó.
- El soporte no es un hito y no entra. El porcentaje es antes de IVA, como el acordado.

Con bases 5, 5 y 2: `FixedAmount` deja 50, 50 y `null`; `RecalculatePercentages` deja 41,66, 41,67 y 16,67 (los centavos los reparte la regla que ya existe). Si
después se agrega otra de 3 con `FixedAmount`, los tres primeros no cambian y la nueva va en `null`.

El tablero toma el porcentaje del anticipo del mismo plan, así que `advanceHold.percent` muestra el recalculado con el mismo `amount`, y sólo con
`projects.billing.manage`.

### 2.8 Contrato

`POST /api/v1/tenants/{tenantId}/projects/{id}/optional-phases/{phaseId}`, con `projects.manage` e `If-Match`, como hoy.

- **Cuerpo opcional:** `{ "paymentPlan": "RecalculatePercentages" | "FixedAmount" }`. Sin cuerpo (con o sin `Content-Type`), con `{}`, con el literal
  `null` o con `paymentPlan: null` es `FixedAmount`.
- **422 `validation.failed`** con la clave `paymentPlan` si llega otro texto, uno vacío o un número entre comillas. Por nombre y sin distinguir mayúsculas.
- **201** con el tablero y su `Location`, sin campos nuevos.
- **Orden de errores:** 428, 403, 422 `validation.failed`, 404, 412, 422 `paused`, 409 `phase_already_added`, 422 `phase_not_optional`. Los que ya existían conservan su orden entre sí.
- **`Executed`:** el valor se ignora y no se crea hito. El cuerpo se valida igual, porque la validación va antes de leer el proyecto.
- **En blanco:** sigue 422 `phase_not_optional`.

```csharp
public sealed record AddProjectOptionalPhaseRequest(string? PaymentPlan);
public sealed record AddProjectOptionalPhaseCommand(
    Guid TenantId, Guid ProjectId, Guid PhaseId, long ExpectedVersion, AddProjectOptionalPhaseRequest? Request) : ICommand<ProjectBoardDto>;
```

El endpoint recibe `AddProjectOptionalPhaseRequest? request` y declara `.Accepts<AddProjectOptionalPhaseRequest>(isOptional: true, "application/json")`.

`GET …/billing` no cambia de forma. **Desviaciones del contrato aprobado:** ninguna.

### 2.9 El handler y la concurrencia

Después de los pasos de hoy: `project.AddOptionalPhase` (que falla antes de tocar nada), `PriceOptionalPhaseAsync`, `Add` del hito si hay monto, auditoría y un solo
`SaveChangesAsync`. Leer el monto después del agregado conserva los códigos de error. Si el monto falta en un proyecto `Fixed`, es un dato roto: lanza y no se
guarda ni la fase ni el hito. Es el mismo 500 que ya da el tablero de ese proyecto.

| Caso | Qué pasa |
| --- | --- |
| La misma fase dos veces | 409 `phase_already_added`; un solo hito |
| La misma fase dos veces a la vez | La `Version` del proyecto separa: un 201 y un 412. Si el `INSERT` llega antes que el `UPDATE` de la versión, choca `IX_project_added_milestones_project_phase`, que `ProjectsUnitOfWork` traduce por nombre al mismo 412 |
| Dos fases distintas a la vez | Igual: la segunda recibe 412 y reintenta |
| Marcar otro hito mientras se agrega la fase | No chocan: el cobro no usa la versión del proyecto |

### 2.10 Migración `AddProjectAddedMilestones`

El `Up` sólo crea `projects.project_added_milestones`; no corre SQL, no altera ni borra nada:

`id uuid` PK, `tenant_id uuid`, `project_id uuid` (FK a `projects.projects`, `ON DELETE CASCADE`), `phase_id uuid`, `name varchar(200)`, `payment_plan varchar(32)`,
`base`, `taxable_base`, `exempt_base` y `tax_amount` `numeric(18,2)`, `created_at timestamptz`; ninguna anulable. Índice único
`IX_project_added_milestones_project_phase` sobre (`project_id`, `phase_id`).

- **Purga de empresa:** `ProjectsTenantDataPurger` la suma antes de `projects`. El `CASCADE` cubre el purgador de un pod viejo.
- **Sondas de referencias:** ninguna. No guarda miembros, clientes, empresas ni archivos.
- **SQL entre módulos:** nada nuevo; el adaptador usa el modelo de EF.

**Convivencia.** Un pod viejo no ve el hito agregado y responde 404 si se intenta marcar ahí: pasa al terminar el despliegue. Si un pod viejo agrega una fase
durante el despliegue, ignora el cuerpo y queda como una de las anteriores (§2.11). El backend sale antes que el frontend.

### 2.11 Fases agregadas antes de este cambio (CA-5)

Quedan **como están**: en el tablero y sin hito. El plan no las suma, la migración no las rellena y volver a agregarlas sigue en 409. Nadie decidió cobrarlas, y
puede que ya se hayan cobrado por fuera. Tampoco las cubre el cobro fuera del alcance (668), porque sus historias están dentro del alcance.

No afecta a producción (§2.2): sólo a datos de desarrollo y a la ventana del despliegue. Al cerrar, la sesión lo registra en la tarjeta. Esta consulta,
de sólo lectura y para correr a mano después de desplegar, las lista (sin ejecutar todavía):

```sql
SELECT p.tenant_id, p.id AS project_id, phase->>'id' AS phase_id, phase->>'name' AS phase_name
FROM projects.projects p
JOIN quotations.quotations q ON q.id = p.quotation_id AND q.tenant_id = p.tenant_id
CROSS JOIN LATERAL jsonb_array_elements(p.quoted_scope->'phases') AS phase
WHERE (phase->>'optional')::boolean AND (phase->>'accepted')::boolean
  AND q.project_plan_pricing->>'billingMode' = 'Fixed'
  AND NOT (q.project_approval->'acceptedOptionalPhaseIds' ? (phase->>'id'))
  AND NOT EXISTS (
    SELECT 1 FROM projects.project_added_milestones m
    WHERE m.project_id = p.id AND m.phase_id = (phase->>'id')::uuid);
```

### 2.12 Auditoría y permisos

- Sigue `projects.project.optional_phase_added`. Sus campos son `quotedScope`, `epics`, `stories` y, si nació hito, también `milestones` y `paymentPlan`. Sólo nombres, nunca montos.
- Ningún permiso nuevo. Quien tiene `projects.manage` crea el hito sin ver su monto; el dinero sigue detrás de `projects.billing.manage`.
- El aislamiento no cambia: el handler revalida empresa y permiso (403), y las dos lecturas nuevas filtran por `tenantId`.

### 2.13 Depende de

- **664 (órdenes de compra):** que valide `milestoneIds` contra `ProjectBillingPlanReader.ReadAsync(...).Milestones` y no contra `IProjectsBillingPlanSource`. Si
  lo hizo por el puerto, se cambia en esta tarjeta. El paso 6 lo prueba.
- **668:** no toca el plan de pagos. Nada más que respetar.
- 725 y 662: nada.

### 2.14 Decisiones tomadas

Decisión tomada: el monto del hito se congela en Proyectos al agregar la fase; alternativa: calcularlo en cada lectura; se deshace con: leerlo del puerto en `Merge`.
Decisión tomada: el IVA se redondea por tasa sobre la fase sola; alternativa: lo que el documento habría sumado de más al aceptarla, que puede diferir en centavos y depende de las otras fases; se deshace con: usar `Allocate` en `PendingOptionalPhaseAmount`.
Decisión tomada: el hito agregado se dispara con la entrega de la fase y se marca a mano; alternativa: cobrarlo al agregarla; se deshace con: cambiar el disparador en `Merge`.
Decisión tomada: el hito lleva un id propio; alternativa: el de la fase, como al aprobar; se deshace con: pasar `phaseId` en `Create`, sólo para los nuevos.
Decisión tomada: con `RecalculatePercentages` todos los hitos aprobados muestran porcentaje, también los acordados por monto; alternativa: sólo los acordados en porcentaje, que no sumarían 100; se deshace con: filtrar en `Merge`.
Decisión tomada: un hito agregado con `FixedAmount` nunca entra al recálculo de otra fase; alternativa: que la última elección mande sobre todos; se deshace con: quitar el filtro por `PaymentPlan` en `Merge`.
Decisión tomada: el porcentaje del anticipo en el tablero sigue al plan; alternativa: conservar allí el acordado; se deshace con: leer el porcentaje sin unir en `ProjectAdvanceReader`.
Decisión tomada: una fase agregada antes de este cambio queda sin hito y se lista con una consulta; alternativa: mostrarla en el plan como un hito por cobrar; se deshace con: una acción que cree el hito que falta.
Decisión tomada: un `paymentPlan` inválido es 422 también en un proyecto por lo ejecutado; alternativa: leer antes el proyecto para ignorarlo; se deshace con: mover el validador después de leer el plan.

### 2.15 Alternativas descartadas

- **Agregar el hito a `ProjectApproval`:** la cotización aprobada no cambia, y sería escribir en otro módulo.
- **Guardar el precio en `QuotedPhase`:** el alcance no tiene dinero por diseño, y un pod viejo que reescriba el `jsonb` lo perdería.
- **Unir el hito en el adaptador de Bootstrapper:** mezclaría datos de Proyectos en un puerto que sólo proyecta Cotizaciones.
- **Unirlo en `ProjectBillingComposer`:** se vería en pantalla y marcarlo daría 404.
- **Rellenar las fases viejas en la migración:** copiaría en SQL el cálculo del IVA y crearía dinero que nadie decidió.

## 3. Código a imitar

| Pieza nueva | Archivo que hace lo mismo |
| --- | --- |
| `ProjectMilestoneAllocation.OptionalPhase` | `OptionalOf`, en el mismo archivo |
| `Quotation.PendingOptionalPhaseAmount` | `Quotation.ApproveProject`, en `Q.Domain/Quotation.cs` |
| `FindOptionalPhaseAsync` en el adaptador | `ProjectsBillingPlanSource.FindAsync` |
| `ProjectAddedMilestone` | `P.Domain/ProjectAdvanceWaiver.cs` |
| Repositorio, configuración, FK y purga | `P.Infrastructure/Persistence/ProjectAdvanceWaiverRepository.cs` y `ConfigureAdvanceWaiver` |
| Traducción del índice a 412 | La rama de `LivePreInvoiceIndex` en `ProjectsUnitOfWork.cs` |
| `paymentPlan` por nombre | `MoveProjectStoryValidator` y `MoveProjectStoryColumn`, en `P.Application/ProjectStories.cs` |
| Cuerpo opcional | `ProvisionQuotationAsync`, en `src/Modules/Messaging/Modules.Messaging.Api/TemplateManagementEndpoints.cs` |
| Reparto de 100 % | `ChargeDraftCalculator`, en `P.Domain/ProjectChargeDraft.cs` |
| Prueba de la migración | `TheAdvanceWaiversUpOnlyCreatesItsTable`, en `T.IntegrationTests/ProjectsMigrationTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD, el `Up` no borra, doble capa de tenant, errores de base traducidos en Infrastructure por nombre de índice, auditoría en la misma transacción, español con tuteo.
- `.claude/rules/projects.md`: el dinero sale sólo por `IProjectsBillingPlanSource` y de lo congelado; el tablero no muestra dinero; el anticipo se calcula al
  leer; los pagos se buscan por proyecto e hito; una vista de toda la empresa no se cae por un proyecto roto; consultas constantes.
- `.claude/rules/quotations-pos-catalog.md`: una cotización aprobada no se edita.
- `.claude/rules/build-y-despliegue.md`: migración aditiva, pods viejos y nuevos a la vez.
- `.claude/rules/pruebas-y-entorno-local.md`: harness y siembra de integración.
- `.claude/rules/sql-entre-modulos.md`: no se lee ninguna columna de otro módulo por nombre.

## 5. Archivos

**Crear**

- `P.Domain/ProjectAddedMilestone.cs`: la entidad y el enum.
- `P.Application/ProjectAddedMilestones.cs`: el puerto del repositorio y `ProjectAddedMilestonePlan.Merge`.
- `P.Infrastructure/Persistence/ProjectAddedMilestoneRepository.cs`: el adaptador.
- `P.Infrastructure/Persistence/Migrations/*_AddProjectAddedMilestones.cs` y su `Designer`: generados con `dotnet ef`.
- `T.UnitTests/ProjectAddedMilestoneTests.cs`: la entidad y `Merge`.
- `T.UnitTests/ProjectBillingPlanReaderTests.cs`: la unión en las dos lecturas y el monto de la fase.
- `T.IntegrationTests/ProjectOptionalPhaseMilestoneApiTests.cs`: de punta a punta.

**Modificar**

- `Q.Domain/ProjectMilestoneAllocation.cs` y `Q.Domain/Quotation.cs`: el monto de una fase opcional.
- `src/Bootstrapper/ProjectsBillingPlanSource.cs`: `FindOptionalPhaseAsync` y su documentación.
- `P.Application/ProjectsPorts.cs`: el método del puerto.
- `P.Application/ProjectBillingPlanReader.cs`: une los hitos y entrega el monto de la fase.
- `P.Application/ProjectAdvances.cs` y `P.Application/ProjectDueMilestones.cs`: leen por `ProjectBillingPlanReader`.
- `P.Application/ProjectOptionalPhases.cs`: cuerpo, validador, hito y auditoría.
- `P.Application/ProjectBillingDtos.cs`: el comentario de `Percent`.
- `P.Api/ProjectsEndpoints.cs`: cuerpo opcional.
- `P.Infrastructure/ProjectsInfrastructureExtensions.cs` y `src/Bootstrapper/Registration/ProjectsRegistration.cs`: registros del repositorio y del validador.
- `P.Infrastructure/Persistence/ProjectsDbContext.cs`, su snapshot, `ProjectsUnitOfWork.cs` y `ProjectsTenantDataPurger.cs`: tabla, índice y purga.
- `T.UnitTests/ProjectsTestDoubles.cs`: `FakeProjectAddedMilestoneRepository`, `FindOptionalPhaseAsync` en el doble del plan y las fábricas.
- `T.UnitTests/AddProjectOptionalPhaseHandlerTests.cs`, `ProjectDueMilestoneReaderTests.cs`, `ProjectAdvanceHandlerTests.cs` y las demás que construyen
  `ProjectBillingPlanReader`: casos nuevos o sólo el constructor.
- `T.IntegrationTests/ProjectsMigrationTests.cs`, `ProjectsTenantDataPurgerTests.cs` y `ProjectsQuotationSeed.cs` (parámetro opcional `serviceTypes` en la
  siembra con cobro, por defecto vacío como hoy).
- `QT.UnitTests/ProjectMilestoneAllocationTests.cs` y `ProjectPlanQuotationTests.cs`.
- `README.md`: «agregar después una fase opcional» (cuerpo, 422, hito, auditoría) y «plan de cobro», donde hoy dice que la fase agregada no sale.
- `.claude/rules/projects.md`: el hito agregado se une sólo en `ProjectBillingPlanReader`, nadie más lee `IProjectsBillingPlanSource`, su monto no se recalcula, y se
  corrige la frase que dice que `ProjectDueMilestoneReader` registra el suyo.

## 6. Pasos

Cada paso escribe primero su prueba y la ve en rojo. En los pasos 1, 2 y 3 el rojo es de compilación y no levanta contenedores.

1. **El monto de la fase en Cotizaciones (CA-3).** En `ProjectMilestoneAllocationTests`:
   - `AnOptionalPhaseAloneRoundsItsVatOncePerRate`: ítems 100,03 y 100,03 al 19 % y 50 exento → base 250,06, gravado 200,06, exento 50, IVA 38,01.
   - `AnOptionalPhaseWithoutItemizedVatIsExempt`: la misma fase → exento 250,06, IVA 0.

   En `ProjectPlanQuotationTests`: `AnApprovedQuotationPricesOnlyAPendingOptionalPhase`: «App móvil» sin aceptar → base 9.500.000; aceptada al aprobar, una fase
   obligatoria, un id desconocido y una cotización sin aprobar → `null`. La aprobación y las líneas quedan iguales.
   Cambio: `OptionalPhase` y `PendingOptionalPhaseAmount`.

2. **La entidad y la unión (CA-1, CA-2).** En `ProjectAddedMilestoneTests`:
   - `AFixedAmountIsAppendedAndKeepsTheAgreedPercents`: 5, 5 y 2 → bases 5, 5, 2; porcentajes 50, 50, `null`.
   - `RecalculatingOnlyChangesThePercentsAndTheyAddUpTo100`: → 41,66, 41,67, 16,67; montos e IVA de los aprobados iguales.
   - `RecalculatingAlsoShowsThePercentOfAnApprovedAmount`: un aprobado con `percent` nulo pasa a tenerlo; la suma es 100.
   - `AFixedAmountStaysOutOfAnotherPhaseRecalculation`: otra de 3 con `FixedAmount`, agregada antes o después → mismos tres porcentajes y `null`.
   - `TheAddedMilestoneIsNeitherAnAdvanceNorDated`: `PhaseDelivery`, con su fase, sin fecha y fuera de `AdvanceMilestones`.
   - `InvalidAmountsAreRejected`: base distinta de gravado + exento, y un negativo.

   Cambio: `ProjectAddedMilestone`, `OptionalPhasePaymentPlan` y `Merge`.

3. **El lector del plan (CA-1, CA-6).** En `ProjectBillingPlanReaderTests`:
   - `OneAndManyReadTheSameAddedMilestones`: dos proyectos con uno agregado cada uno; cada quien ve sólo el suyo, igual en `ReadAsync` y `ReadManyAsync`, con una sola consulta de agregados.
   - `AnExecutedOrBlankProjectHasNoPhasePrice`: `PriceOptionalPhaseAsync` devuelve `null`.
   - `AFixedProjectWithoutAPhasePriceFailsLoudly`: lanza.
   - `OnlyThePlanReaderDependsOnTheBillingPlanSource`: recorre los constructores de `Modules.Projects.Application`. Es una guarda de arquitectura: ningún caso
     visible distingue hoy a los dos lectores que se cambian, porque el hito agregado no es anticipo ni lleva fecha.

   Se ajustan `AProjectWithoutAPlanIsLoggedAndTheOthersAreListed` (el registro es ahora de `ProjectBillingPlanReader`, con los mismos ids y sin el nombre) y las
   de la lista, que siguen afirmando una sola consulta de planes. Cambio: puertos, lector, `ProjectAdvanceReader` y `ProjectDueMilestoneReader`.

4. **El handler (CA-1, CA-4, CA-6).** En `AddProjectOptionalPhaseHandlerTests`:
   - `AddingWithoutABodyFreezesAFixedAmountMilestone`: `Request` nulo → un hito con los montos del puerto, `FixedAmount`, un guardado y los cinco campos auditados.
   - `TheChosenPaymentPlanIsKept`: `RecalculatePercentages`, también en minúsculas.
   - `AnUnknownPaymentPlanIs422OnItsField`: `"Half"`, `""` y `"1"` → `PaymentPlan`; nada se guarda. Sin permiso sigue 403, y gana al 404.
   - `AnExecutedProjectAddsThePhaseWithoutAMilestone`: con y sin valor; tres campos auditados.
   - `AMissingPriceSavesNothing`: lanza, sin guardados ni auditoría.
   - En las pruebas que ya existen de 409, 422, 412 y pausado se afirma que no nació hito.

   Cambio: comando, validador y handler.

5. **La tabla.** `TheAddedMilestonesUpOnlyCreatesItsTable`, en `ProjectsMigrationTests`: sólo `CreateTable` y su índice único. En `ProjectsTenantDataPurgerTests`: la
   tabla sembrada y en la lista esperada. Cambio: configuración, migración, repositorio, unidad de trabajo y purga. Se comprueba además
   `TenantDeletionCoverageTests`.

6. **De punta a punta.** En `ProjectOptionalPhaseMilestoneApiTests`, sobre la siembra `Fixed` en COP, con «Integraciones» (1.234.567) al 19 %:
   - `AnOldClientWithoutABodyAddsABillableMilestone` (CA-1, CA-3, CA-4, CA-5): sin cuerpo ni `Content-Type` → 201. `GET …/billing` trae el quinto hito con base
     1.234.567, IVA 234.567,73 y `percent` nulo; los otros cuatro, idénticos; `agreed` 13.734.567; `charges` vacío. El tablero y la lista no traen ese monto.
     Marcarlo da 201 con esos montos, y marcarlo otra vez, 409.
   - `RecalculatingShowsPercentsThatAddUpTo100` (CA-2): 30,22, 37,78, 7,56, 15,11 y 9,33; los montos no cambian y la cotización tampoco.
   - `AnInvalidPaymentPlanIs422AndAnEmptyJsonBodyIsNot`: `errors.paymentPlan`; y `Content-Type: application/json` con cuerpo vacío → 201.
   - `AnExecutedProjectGetsNoMilestone` (CA-6): 201 y `milestones[]` igual que antes.
   - `TwoAdditionsAtOnceLeaveOneMilestone`: un 201, un 412 y un hito.
   - `ASecondRowOfTheSamePhaseIsAConcurrencyConflict`: dos altas directas por la unidad de trabajo → `RequestConcurrencyException`. Fuerza el índice, que la versión tapa en la prueba anterior.
   - `APurchaseOrderCoversTheAddedMilestone`: con la ruta de la 664, `milestoneIds` con el id nuevo → aceptada, y el cobro que nace de él la toma.

   Se corren también, filtradas por nombre, `TheBoardRoutesStillCarryNoMoney` y las de `ProjectOptionalPhasesApiTests`. Cambio: endpoint, adaptador y registros.

7. **Documentos.** README y `.claude/rules/projects.md`. Build de la solución sin avisos nuevos.

CA-5 queda cubierto por el paso 6 (`charges` vacío hasta marcar), por el paso 5 (el `Up` no crea filas) y por el registro de la sesión al cerrar.

## 7. Atajos prohibidos

- Sumar el hito sólo en `GET …/billing`, o en el DTO.
- Calcular el IVA en el adaptador, en el handler o con una tasa fija del 19 %.
- Repetir `ItemizesVat` o el reparto de `CentDistribution` en vez de llamarlos.
- Cambiar `ProjectApproval`, `ProjectPricing` o un monto aprobado para que «cuadre».
- Guardar los porcentajes recalculados, o ajustar un monto por redondeo.
- Poner el monto en `QuotedScope`, `Project`, `ProjectBoardDto` o la auditoría.
- Usar `Enum.TryParse` para `paymentPlan`: acepta números.
- Dejar el repositorio como parámetro opcional del lector para no tocar las pruebas.
- Atrapar cualquier `23505`, o tragarse el monto que falta y agregar la fase sin hito.
- Rellenar las fases viejas en la migración o al leer.
- Pruebas que calculen lo esperado con `Merge`, `Distribute` u `OptionalPhase`: los esperados son los literales de §6.

## 8. Lo que queda al criterio del implementador

- Los textos en español del 422 y los mensajes internos de las excepciones.
- Nombres privados, cómo compartir `RateOf` entre `Allocate` y `OptionalPhase`, y el reparto de los casos en teorías.
- Cómo se arma la siembra `serviceTypes`, si los montos esperados siguen literales.
- El reparto en commits, con al menos uno por módulo.

No queda a su criterio: dónde se une el hito, qué se congela, el orden de errores, el nombre del índice ni lo que se hace con las fases viejas.
