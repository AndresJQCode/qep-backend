# 673 — Proyectos: rentabilidad del proyecto

- Tarjeta: 673. Rebanada 18 de 21, segunda de dos tarjetas de backend. Va después de la 672 (costo por hora).
- Rama: `feature/project-billing-lot-662`, desde `develop` `b97d86ca9`. Orden del lote: 725, 662, 664, 668, 670, 672, **673**, 676.

En las rutas de este documento, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Comparar lo facturado y cobrable de un proyecto con el costo de sus horas, por fase y por persona.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa 18 (Rentabilidad).
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

Pedido del owner, literal: «agrupa todas las tarjetas que puedas trabajar en esta sesion y así correr un solo gate».

Criterios de aceptación (copiados de la tarjeta; el número es para citarlos):

- (CA-1) Cada hora usa el costo vigente en su fecha.
- (CA-2) Lo no facturable suma costo; un cobro anulado o en borrador no suma ingreso.
- (CA-3) El margen de una fase es `null` hasta que todas sus historias estén hechas.
- (CA-4) Las horas de roles sin costo se cuentan en `minutesWithoutCost` y no como costo cero.
- (CA-5) Con `revenue` en cero, `marginPercent` es `null`.
- (CA-6) Los totales cuadran con la suma de fases y fuera del alcance, y con la suma de personas.

Contrato aprobado por el owner (2026-12-22): bajo `/api/v1/tenants/{tenantId}`, propuesto.

- `GET /projects/{id}/profitability` con `projects.billing.manage`: `agreed`, `revenue`, `cost`, `margin`, `marginPercent`, `minutes`, `byPhase[]` {`minutes`,
  `estimatedMinutes`, `value`, `cost`, `margin`, `status`}, `outOfScope`, `byMember[]` {`roleName`, `minutes`, `valueAtRate`, `cost`, `margin`},
  `minutesWithoutCost`.
- `revenue`: cobros confirmados y facturados, antes de IVA.
- Lo que no cambia: los cobros.

Fuera de esta rebanada: el estado «Entregada» de una fase (entrega 4). Atajos aprobados por el owner: ninguno.

## 2. Diseño

### 2.1 Términos

- **Rentabilidad** (`Profitability`): diferencia entre lo facturado y cobrable de un **Proyecto** y el costo de sus horas. nuevo
- **Costo por hora** (`HourlyCost`): lo que le cuesta a la empresa una hora de un **Rol** desde una fecha. _Evitar:_ tarifa. nuevo

En este documento, una historia está **dentro del alcance** si no lleva la marca `OutOfScope`; una fila **suelta** es la de las historias dentro del alcance sin
épica.

### 2.2 Lo verificado en el código

- `TimeEntry.Date` ya es la fecha local de la empresa: se compara con `effectiveFrom` sin convertir zonas.
- La base de un cobro por horas ya viene **sin** el anticipo descontado (`ChargeDraftCalculator`, 655), y la del cobro del anticipo es completa. Sumar las bases no lo
  cuenta dos veces. `ProjectBillingTotalsDto.Charged` ya lo hace así.
- `ProjectBillingTotalsDto.Agreed` es la base de los hitos más la del soporte, y `null` en `Executed`.
- El precio cotizado de una fase no llega hoy a Proyectos. Vive en `Quotation.ProjectPlan.Scope`, en el `Value` de cada ítem, que suma el precio de la fase o el
  global repartido; al aprobar, un ítem que no cuadra es un hueco que lo impide, y después el precio no se edita. `QuotedScope`, la foto del proyecto, guarda horas
  y ningún precio, a propósito.
- La mesa 18 define «Valor» como el precio cotizado de la fase, y «Valor a tarifa» como todas las horas de la persona por la tarifa de su rol.
- Una historia con tiempo no se puede borrar.

### 2.3 Piezas

| Pieza | Capa | Qué hace |
| --- | --- | --- |
| `ProjectProfitabilityCalculator` | `P.Domain` | Función pura: todas las sumas y todas las reglas. El único sitio que calcula rentabilidad. |
| `ProjectChargeTotals` | `P.Domain` | La base de los cobros vigentes y lo acordado: hoy las suma `ProjectBillingComposer`; pasan aquí y las usan los dos. |
| `ProjectPhaseStatus` | `P.Domain` | `NotStarted`, `InProgress`, `Done`. Viaja por nombre. |
| `GetProjectProfitabilityHandler` | `P.Application` | Permiso, lecturas, cálculo y nombres. |
| `ITimeEntryRepository.ListCostedAsync` | `P.Application`, adaptador en `P.Infrastructure` | Las horas del proyecto, una fila por registro, en una consulta sin seguimiento. |
| `IProjectsBillingPlanSource.ListItemValuesAsync` | `P.Application`, adaptador en Bootstrapper | El valor cotizado de cada ítem con su fase. No suma. Lo llama sólo `ProjectBillingPlanReader.ListItemValuesAsync(tenantId, project, ct)`, que desde la 670 es el único consumidor de ese puerto. |
| Una ruta | `P.Api` | `GET /{id:guid}/profitability`. |

Sin tablas, sin migración y sin escrituras: no hay auditoría, purga, sondas ni concurrencia que resolver.

```csharp
// P.Domain/ProjectProfitability.cs
public sealed record CostedHour(Guid StoryId, Guid MemberId, DateOnly Date, int Minutes, bool Billable);

public sealed record ProjectProfitability(
    decimal? Agreed, decimal Revenue, IReadOnlyList<CurrencyRevenue> OtherCurrencyRevenue,
    decimal Cost, decimal Margin, decimal? MarginPercent, int Minutes, int MinutesWithoutCost,
    IReadOnlyList<PhaseProfitability> Phases, OutOfScopeProfitability OutOfScope, IReadOnlyList<MemberProfitability> Members);

public static class ProjectProfitabilityCalculator
{
    // quotedValues: el valor cotizado por fase (Guid.Empty = ítems sueltos); null cuando el proyecto se cobra por lo ejecutado.
    public static ProjectProfitability Compute(
        Project project, string currency, decimal? agreed, IReadOnlyCollection<ProjectCharge> charges, IReadOnlyList<CostedHour> hours,
        ProjectMemberRates rates, ProjectRoleCosts costs, IReadOnlyDictionary<Guid, decimal?>? quotedValues);
}
```

### 2.4 El costo de una hora (CA-1, CA-2, CA-4)

- El rol es el que la persona tiene **hoy** en el equipo (`ProjectMemberRates.RoleOf`): el mismo con que se valoran sus horas. El costo es
  `ProjectRoleCosts.InForce(rol, moneda del proyecto, fecha de la hora)`.
- El valor es `HourValue.Of(minutos, costo)`, redondeado **por registro**. Todos los totales suman esos valores ya redondeados.
- Cuentan todas las horas, facturables o no, cobradas o no.
- Sin costo —la persona no tiene rol, o el rol no tiene costo en esa moneda y esa fecha— los minutos van a `minutesWithoutCost` y la hora no suma a `cost`. Un costo de 0
  sí es un costo.
- La moneda es la del proyecto (`LoadedProjectRates.Currency`). No se convierte: un proyecto en dólares necesita costos en dólares (672, D-1).

### 2.5 El ingreso y lo acordado

- **`revenue`**: suma de `ProjectCharge.Base` de los cobros `Confirmed`, `Invoiced` y `Paid` (`TimeEntryBilling.BilledStatuses`), de cualquier `kind`: hito, soporte,
  horas, fuera del alcance (668) y el hito de una fase opcional (670). `Draft` y `Voided` no suman.
- **Anticipo.** Cuenta completo cuando su cobro queda confirmado, y los cobros por horas cuentan con la base ya descontada. Anticipo de 2.000.000 y un cobro de
  5.000.000 en horas que le descontó 2.000.000: 2.000.000 + 3.000.000 = 5.000.000. No se resta ni se suma `AdvanceApplied`. Anular el cobro que lo descontó quita sus
  3.000.000 y deja el anticipo.
- **Otra moneda.** Un cobro congela su moneda. En un proyecto en blanco cuya empresa cambió de moneda puede haber cobros en la anterior: no se suman a `revenue` y salen en
  `otherCurrencyRevenue[]` (D-2). En un proyecto con cotización está siempre vacío.
- **`agreed`**: la base de los hitos y del soporte del plan, la misma cifra de `GET …/billing`; `null` en un proyecto por lo ejecutado o en blanco. Incluye el hito de la
  670 y no el cobro fuera del alcance.
- **`margin`** = `revenue` − `cost`, y puede ser negativo. **`marginPercent`** = `margin` / `revenue` × 100, a dos decimales y con el medio alejándose de cero;
  `null` con `revenue` 0 (CA-5). Con `minutesWithoutCost` mayor que 0 el margen total está inflado: la pantalla lo avisa con ese campo.

### 2.6 Por fase (CA-3)

Una fila por épica, en el orden del tablero, y al final la suelta, sólo si hay historias dentro del alcance sin épica o ítems cotizados sueltos. Cuenta sólo lo de
historias dentro del alcance, en la épica que la historia tiene hoy.

- **`estimatedMinutes`**: horas cotizadas de los ítems de la fase × 60, redondeadas al minuto. `null` en una épica creada en el proyecto y en un proyecto en
  blanco. No es un tope.
- **`value`**, según cómo se cobra:
  - Por cotización: la suma del valor cotizado de los ítems de la fase de origen. `null` en una épica sin fase de origen, o si algún ítem no tiene valor.
  - Por lo ejecutado o en blanco: las horas **facturables** de la fase por la tarifa de cada persona. `null` si a alguna le falta tarifa: un total a medias engaña
    (el criterio de `EstimateOf`).
- **`status`**: `NotStarted` si no hay historias, o todas están en `ToDo` y nadie registró tiempo; `Done` si hay historias y todas están en `Done`; en otro caso,
  `InProgress`. «Entregada» llega con la entrega 4.
- **`margin`** = `value` − `cost`, y sólo si la fase está `Done`, tiene `value` y no tiene minutos sin costo. Si no, `null`.
- Una historia fuera del alcance puesta en la épica no retrasa su estado ni entra a su fila.

**`outOfScope`** es un objeto, siempre presente, con las historias `OutOfScope` de cualquier épica: `minutes`, `value` (horas facturables a tarifa, `null` si falta
alguna), `cost` y `minutesWithoutCost`. No lleva margen ni estimado: no hay contra qué. En un proyecto en blanco va en ceros.

### 2.7 Por persona

Una fila por persona con tiempo en el proyecto, dentro o fuera del alcance, ordenadas por nombre y después por id. Quien está en el equipo sin horas no sale.

- **`valueAtRate`**: **todas** sus horas por la tarifa de su rol, redondeadas por registro (`ProjectMemberRates.ValueOf`). No es lo facturado: sirve para
  comparar. `null` si no hay tarifa.
- **`cost`** y `minutesWithoutCost`: como arriba.
- **`margin`** = `valueAtRate` − `cost`; `null` si falta la tarifa o hay minutos sin costo.
- Una persona sin rol sale igual, con `roleName`, `valueAtRate` y `margin` en `null`, `cost` 0 y todos sus minutos en `minutesWithoutCost`.

### 2.8 Lo que cuadra (CA-6)

Exactamente, sin tolerancia, para `minutes`, `cost` y `minutesWithoutCost`:

- total = suma de `byPhase` + `outOfScope`;
- total = suma de `byMember`.

Los márgenes **no** cuadran entre sí, y no deben: el total compara lo cobrado; la fase, su valor; la persona, su tarifa. Se escribe en el DTO para que nadie lo
«corrija».

### 2.9 Lecturas

En este orden, y ninguna por fila, fase ni persona:

1. Permiso.
2. Las horas (`ListCostedAsync`), antes que el proyecto: toda historia con tiempo ya existe cuando se carga.
3. El proyecto con sus historias; si no existe, 404.
4. `ProjectMemberRatesLoader.LoadAsync`: plan, roles, ajustes y moneda de la empresa.
5. Los costos (`IProjectRoleCostRepository.ListAsync`) y los cobros (`ListByProjectAsync`).
6. Sólo si se cobra por cotización, los valores de los ítems (`ProjectBillingPlanReader.ListItemValuesAsync`).
7. Los nombres (`IProjectsMemberDirectory.FindNamesAsync`), una llamada; sin nombre, «Sin nombre».

Si entre 2 y 3 alguien borra una hora y su historia, esa hora se descarta **antes** de sumar, para que todo siga cuadrando.

`ListItemValuesAsync(tenantId, quotationId)` devuelve `IReadOnlyList<ProjectsQuotedItemValue(Guid? PhaseId, decimal? Value)>?`: proyecta `ProjectPlan.Scope` de la
cotización y no calcula; `null` si no hay plan, que en un proyecto cotizado es un dato roto: el lector lanza, como `NoPlan`. Va en método aparte y no en `ProjectsBillingPlan`:
el tablero, la lista y los procesos leen ese plan y no necesitan los precios de fase.

### 2.10 Contrato

`GET /api/v1/tenants/{tenantId}/projects/{id}/profitability` → 200:

| Campo | Tipo |
| --- | --- |
| `currency` | texto: la de todos los montos |
| `agreed` | decimal o `null` |
| `revenue`, `cost`, `margin` | decimal |
| `marginPercent` | decimal o `null` |
| `minutes`, `minutesWithoutCost` | entero |
| `otherCurrencyRevenue[]` | `{ currency, value }`, casi siempre vacío |
| `byPhase[]` | `{ epicId, name, minutes, estimatedMinutes, value, cost, margin, status, minutesWithoutCost }`; `epicId` y `name` son `null` en la fila suelta |
| `outOfScope` | `{ minutes, value, cost, minutesWithoutCost }` |
| `byMember[]` | `{ memberId, name, roleName, minutes, valueAtRate, cost, margin, minutesWithoutCost }` |

Errores: 403 `authorization.denied` o `tenancy.module_not_enabled`; 404 `projects.project.not_found`. Funciona con el proyecto pausado. Los montos van antes de IVA.

#### Desviaciones del contrato

- **D-1. Campos que la pantalla necesita y el contrato no nombra:** `currency`; `epicId` y `name` en la fase; `memberId` y `name` en la persona;
  `minutesWithoutCost` en cada fila, sin el cual un costo parcial parece completo.
- **D-2. `otherCurrencyRevenue[]`.** Sumar dos monedas da una cifra falsa, y callar un cobro también.
- **D-3. El margen de una fase o de una persona también es `null` con minutos sin costo.** Mostrarlo sería contarlos como costo cero (CA-4). El margen total sigue
  siendo una cifra, como fijó el contrato.
- **D-4. `outOfScope` no lleva `margin` ni `status`.** La mesa 18 pone un guion y el estado del cobro, que ya sale de `GET …/billing`.

### 2.11 Permisos

Doble capa con `projects.billing.manage`: la ruta y `ProjectsAuthorization.EnsureAsync`. No basta `projects.manage`. El tablero, la lista y el alcance cotizado no
cambian. Los valores de ítem que hoy ninguna respuesta de Proyectos muestra salen **sólo** aquí, sumados por fase. El cliente nunca los ve: no hay camino desde el
enlace público ni el PDF.

### 2.12 Depende de

- **672:** `ProjectRoleCosts.InForce` e `IProjectRoleCostRepository.ListAsync(tenantId)`.
- **668:** que el cobro `OutOfScope` confirmado lleve su `Base` antes de IVA, y que sus horas sean las de historias `OutOfScope`.
- **670:** que `ProjectBillingPlanReader` devuelva el plan con el hito agregado, para que `agreed` lo sume sin código propio, y que su cobro sea un `ProjectCharge`
  normal. `FindOptionalPhaseAsync` da el monto de una sola fase todavía sin agregar; no sirve para todas. El valor de una fase agregada sale de sus ítems, como el de
  las demás, también si se agregó antes de la 670 y no tiene hito.

### 2.13 Decisiones tomadas

Decisión tomada: `revenue` suma `Confirmed`, `Invoiced` y `Paid`, y el anticipo cuenta completo desde que se confirma; alternativa: reconocerlo a medida que se descuenta; se deshace con: cambiar la suma en `ProjectChargeTotals`.
Decisión tomada: el costo usa el rol que la persona tiene hoy en el equipo; alternativa: el rol congelado en las horas ya cobradas; se deshace con: leer `RoleId` de `project_charge_lines`.
Decisión tomada: la tarifa de `valueAtRate` y del valor por lo ejecutado es la de hoy, igual que en la lista de horas; alternativa: la congelada en las líneas cobradas; se deshace con: sumar esas líneas.
Decisión tomada: el valor de una fase es su precio cotizado por cotización, y sus horas facturables a tarifa por lo ejecutado; alternativa: `null` por lo ejecutado; se deshace con: devolver `null` en ese modo.
Decisión tomada: `valueAtRate` incluye las horas no facturables, para que valga por los mismos minutos que muestra la fila; alternativa: sólo las facturables; se deshace con: un filtro en el cálculo.
Decisión tomada: los estados de fase son `NotStarted`, `InProgress` y `Done`; alternativa: esperar a «Entregada»; se deshace con: sumar un valor al enum en la entrega 4.
Decisión tomada: las historias fuera del alcance no cuentan para terminar una fase; alternativa: exigirlas también; se deshace con: quitar el filtro al calcular el estado.
Decisión tomada: una fase sin historias está `NotStarted` y sin margen; alternativa: darla por hecha; se deshace con: cambiar esa condición.
Decisión tomada: el margen total se muestra aunque haya minutos sin costo; alternativa: `null`; se deshace con: la misma condición de las filas.

### 2.14 Alternativas descartadas

- **Camino corto: minutos sumados × costo.** No cuadra con el redondeo por registro ni con un costo que cambió a mitad de mes.
- **Camino corto: el estimado (horas × tarifa) como valor de la fase.** No es el precio acordado, que el líder puede mover.
- **Camino corto: la base del hito de entrega como valor de la fase.** Un hito no es una fase: el anticipo cubre varias.
- **Guardar la rentabilidad o el costo de cada hora.** Corregir un costo pasado la dejaría vieja.
- **Calcular en SQL.** Repetiría la vigencia, la tarifa y el redondeo.
- **Un aviso o una exportación.** Nadie los pidió.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| --- | --- |
| Cálculo puro con sus registros | `ChargeDraftCalculator` en `P.Domain/ProjectChargeDraft.cs` |
| Handler de lectura con dinero y su DTO | `P.Application/ProjectUnbilledTime.cs` |
| Suma redondeada por registro | `HourValue` y `ProjectMemberRates` en `P.Domain/TimeEntryBilling.cs` |
| Fases con fila suelta y estimado | `PhasesOf` en `P.Application/ProjectChargeDraftReader.cs` |
| Totales que se extraen | `Compose` en `P.Application/ProjectBilling.cs` |
| Consulta de horas sin seguimiento | `ListByChargeAsync` en `P.Infrastructure/Persistence/ProjectsRepositories.cs` |
| Puerto a Cotizaciones | `src/Bootstrapper/ProjectsBillingPlanSource.cs` |
| Ruta | `GET /{id:guid}/billing` en `P.Api/ProjectsEndpoints.cs` |
| Pruebas del cálculo | `T.UnitTests/ChargeDraftCalculatorTests.cs` |
| Pruebas HTTP con horas y cobros | `T.IntegrationTests/ProjectUnbilledTimeApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: BFF con el motivo en el DTO; un agregado que la pantalla no puede calcular es un endpoint; doble capa y 403; TDD; editar los `.cs` con la herramienta
  de edición.
- `.claude/rules/projects.md`: el dinero sale por `IProjectsBillingPlanSource`; el adaptador no calcula; el tablero no muestra dinero; se redondea por registro; las
  bases vienen sin el anticipo; la tarifa por moneda vive en `ProjectRateCard`.
- `.claude/rules/sql-entre-modulos.md`: el adaptador usa LINQ sobre el modelo, no nombres de columna.
- `.claude/rules/quotations-pos-catalog.md`: el plan y el precio de una cotización de proyecto.
- `.claude/rules/pruebas-y-entorno-local.md`: arnés y evidencia.

## 5. Archivos

Crear:

- `P.Domain/ProjectProfitability.cs`: registros, `ProjectPhaseStatus` y el cálculo.
- `P.Domain/ProjectChargeTotals.cs`: base de los cobros vigentes.
- `P.Application/ProjectProfitability.cs`: DTO, consulta y handler.
- `T.UnitTests/ProjectProfitabilityCalculatorTests.cs`: las reglas.
- `T.UnitTests/ProjectProfitabilityHandlerTests.cs`: permiso, 404, lecturas y nombres.
- `T.IntegrationTests/ProjectProfitabilityApiTests.cs`: HTTP y Postgres.

Modificar:

- `P.Application/ProjectsPorts.cs`: `ListCostedAsync`, `ListItemValuesAsync` y `ProjectsQuotedItemValue`.
- `P.Application/ProjectBillingPlanReader.cs`: `ListItemValuesAsync`.
- `P.Application/ProjectBilling.cs`: usa la suma compartida; su respuesta no cambia.
- `P.Infrastructure/Persistence/ProjectsRepositories.cs`: `ListCostedAsync`.
- `src/Bootstrapper/ProjectsBillingPlanSource.cs`: `ListItemValuesAsync`.
- `src/Bootstrapper/Registration/ProjectsRegistration.cs`: registra el handler.
- `P.Api/ProjectsEndpoints.cs`: la ruta.
- `T.UnitTests/ProjectsTestDoubles.cs`: los dobles de los dos métodos nuevos.
- `T.IntegrationTests/ProjectsAccessApiTests.cs`: la ruta en otra empresa y con el módulo apagado.
- `T.IntegrationTests/ProjectsQuotationSeed.cs`: el comentario de los precios trampa; el del ítem sale ahora, sumado, sólo en esta ruta.
- `README.md`: sección de la rentabilidad.
- `.claude/rules/projects.md`: qué cuadra y qué no, de dónde sale el valor de la fase y que el costo se redondea por registro.

## 6. Pasos

Bloque único, un implementador. Los valores esperados son literales resueltos a mano, no llamadas a `HourValue`.

1. **Costo de cada hora (CA-1, CA-2, CA-4).** `ProjectProfitabilityCalculatorTests`:
   - `EachHourUsesTheCostOfItsDate`: 60.000 desde enero y 70.000 desde marzo; una hora el 28 de febrero y otra el 1 de marzo dan 130.000.
   - `TheCostIsRoundedPerEntry`: tres registros de 7 minutos a 65.000 dan 22.749,99, no 22.750,00.
   - `ANonBillableHourCosts`.
   - `HoursWithoutACostAreCountedApart`: persona sin rol, rol sin costo, fecha anterior al primer costo y costo sólo en otra moneda; los cuatro en
     `minutesWithoutCost`. Un rol con costo 0 no.

   Cambio: `CostedHour` y los totales de costo.
2. **Ingreso (CA-2, CA-5).**
   - `OnlyLiveChargesAreRevenue`: uno por estado, con bases distintas; suman `Confirmed`, `Invoiced` y `Paid`. Se prueba con los cuatro `kind`.
   - `ADiscountedAdvanceIsCountedOnce`: el ejemplo de §2.5 da 5.000.000.
   - `WithoutRevenueThereIsNoPercent`: `margin` −130.000 y `marginPercent` `null`.
   - `TheMarginPercentHasTwoDecimals`: 47.600.000 y 26.294.000 dan 21.306.000 y 44,76.
   - `AChargeInAnotherCurrencyGoesApart`.

   Cambio: `ProjectChargeTotals`, con `ProjectBillingComposer` usándolo. `ProjectBillingHandlerTests` sigue en verde sin tocarla.
3. **Fases (CA-3).**
   - `APhaseHasNoMarginUntilEveryStoryIsDone`: dos historias, una en `InReview`: `InProgress` y `null`; las dos en `Done`: `Done` y valor menos costo.
   - `ThePhaseStatusFollowsItsStoriesAndItsTime`: sin historias, todas en `ToDo`, y todas en `ToDo` con tiempo.
   - `AnOutOfScopeStoryInTheEpicDoesNotHoldThePhase`.
   - `AQuotedPhaseIsWorthItsQuotedPrice`, distinto de su estimado; una épica del proyecto da `value` y `estimatedMinutes` en `null`.
   - `AnExecutedPhaseIsWorthItsBillableHours`; con una hora sin tarifa, `null`. Un proyecto en blanco se comporta igual y `agreed` es `null`.
   - `APhaseWithHoursWithoutCostHasNoMargin`, aunque esté hecha.
   - `TheLooseRowOnlyAppearsWithSomethingInIt`.

   Cambio: filas de fase y fuera del alcance.
4. **Personas y cuadre (CA-6).**
   - `AMemberWithoutARoleIsListedWithoutMargin`.
   - `TheValueAtRateCoversEveryHour`, también la no facturable.
   - `EveryTotalAddsUpByPhaseAndByMember`: un proyecto con dos fases, sueltas, fuera del alcance, tres personas, minutos que redondean y horas sin costo; se
     comparan `minutes`, `cost` y `minutesWithoutCost` por los dos caminos y contra un literal.

   Cambio: filas de persona.
5. **Handler.** `ProjectProfitabilityHandlerTests`:
   - `WithoutBillingManageNothingIsRead`: 403 y ningún doble consultado.
   - `AnUnknownProjectIsNotFound`.
   - `ItAsksTheSameNumberOfQueriesForAnySize`: con 1 y con 20 personas y fases, cada puerto se llama una vez.
   - `TheQuotedValuesAreOnlyReadForAFixedProject`.
   - `AnHourOfAStoryThatIsGoneIsLeftOutOfEverySum`.

   Cambio: DTO, handler, puertos y registro.
6. **HTTP y Postgres.** `ProjectProfitabilityApiTests` (integración, filtrable por nombre):
   - `AFixedProjectComparesItsChargesWithItsCost`: proyecto cotizado en COP con tarifa, costos por `PUT …/cost`, horas de dos meses, un cobro confirmado, uno anulado y una
     historia fuera del alcance. Afirma cada campo con literales; el valor de «Descubrimiento» es 2.469.134 (sus dos ítems), no `TrapPhasePrice`. Deja evidencia.
   - `ABlankProjectHasNothingAgreed`: mismos campos, `agreed` `null` y fila suelta.
   - `ItIs403WithoutBillingManageAndForAnotherTenant`, con `read` y `manage`.

   Cambio: consulta, adaptador y ruta. `TheBoardRoutesStillCarryNoMoney` y los totales de `ProjectBillingApiTests` siguen en verde sin tocarlas.
7. **Documentación:** README y regla.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 1, 6 |
| CA-2 | 1, 2, 6 |
| CA-3 | 3 |
| CA-4 | 1, 3, 4 |
| CA-5 | 2 |
| CA-6 | 4, 5 |

## 7. Atajos prohibidos

- Multiplicar minutos ya sumados por el costo o la tarifa, o ajustar un total para que cuadre.
- Restar `AdvanceApplied` de `revenue`, o sumar líneas de cobro en lugar de bases.
- Repetir la suma de `charged` o de `agreed` en vez de compartirla.
- Tratar una hora sin costo o sin tarifa como 0 en un margen.
- Decidir la vigencia del costo aquí: es de `ProjectRoleCosts`.
- Meter los valores de ítem en `ProjectsBillingPlan`, `IProjectsQuotationSource`, `QuotedScope` o el tablero.
- Que el adaptador sume o elija.
- Una consulta por persona, fase o costo.
- Calcular el esperado de una prueba con el mismo código que se prueba.

## 8. Lo que queda al criterio del implementador

- La estructura interna del cálculo y cómo reparte las horas, mientras cada una se valore una sola vez.
- Los nombres de los registros y DTO que no están en el contrato.
- Los números exactos de `EveryTotalAddsUpByPhaseAndByMember` y de las pruebas HTTP.
- Dónde queda cada texto del README.
