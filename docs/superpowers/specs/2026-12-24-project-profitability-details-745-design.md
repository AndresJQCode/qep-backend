# 745 — Proyectos: los datos que le faltan a la rentabilidad

- Tarjeta: <https://trello.com/c/rGuC5kTJ>. Viene de <https://trello.com/c/LZNp7hjB>.
- Rama: `feat/project-profitability-details-745`, desde `develop` `9a481ab1b`.

En las rutas de este documento, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

La mesa 18 (Rentabilidad) muestra datos que `GET /projects/{id}/profitability` no trae, y el frontend no los calcula.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa 18 (Rentabilidad)
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

Contrato actual, según la tarjeta: `GET /api/v1/tenants/{tenantId}/projects/{id}/profitability`, con `projects.billing.manage`. Trae `byPhase[]` (`minutes`, `estimatedMinutes`, `value`,
`cost`, `margin`, `status`), `outOfScope` (`minutes`, `value`, `cost`) y `byMember[]` (`minutes`, `valueAtRate`, `cost`, `margin`). En la raíz no hay totales de valor a tarifa ni de
margen por persona.

Criterios de aceptación (los requisitos de la tarjeta, literales; el número es para citarlos):

- (CA-1) El porcentaje de margen de cada fase, nulo cuando el margen es nulo.
- (CA-2) Cuántos minutos supera una fase su estimado, nulo o cero si no lo supera.
- (CA-3) El total de valor a tarifa y el total de margen de «Por persona», definidos como en la mesa (los márgenes de las filas no suman el margen del proyecto).
- (CA-4) Qué hitos o cobros suman en `revenue` (la mesa dice «Anticipo y Hito 2»).
- (CA-5) El estado del cobro adicional de la fila «Fuera del alcance cotizado» (la mesa dice «Cobro en borrador»).
- (CA-6) Lo que no cambia: los campos actuales, el permiso y los errores.

Los nombres finales los fija el backend y se comentan en la tarjeta. Decisiones pendientes del owner: ninguna. Atajos aprobados por el owner: ninguno.

## 2. Diseño

### 2.1 Términos

- **Rentabilidad** (`Profitability`): diferencia entre lo facturado y cobrable de un **Proyecto** y el costo de sus horas.
- **Cobro** (`ProjectCharge`): lo que se le cobra al cliente de un **Proyecto** en un momento dado. _Evitar:_ cuenta de cobro.
- **Anticipo** (`Advance`): **Hito** que se cobra al aprobar la cotización. _Evitar:_ abono, cuota inicial.
- **Tarifa** (`HourlyRate`): valor de venta de una hora de un **Rol**.
- **Costo por hora** (`HourlyCost`): lo que le cuesta a la empresa esa hora. _Evitar:_ tarifa.
- **Por cotización** (`Fixed`) y **Por lo ejecutado** (`Executed`): las dos formas de cobro.

No hay términos nuevos: el glosario no cambia.

### 2.2 Lo verificado en el código

- Todo se calcula en `ProjectProfitabilityCalculator.Compute`, una función pura que ya recibe **todos** los cobros del proyecto (`IProjectChargeRepository.ListByProjectAsync`, sin filtro
  de estado ni de tipo). No hace falta ninguna lectura nueva.
- `revenue` es `ProjectChargeTotals.ByCurrency(charges, currency).Own.Charged`: la `Base` de los cobros `Confirmed`, `Invoiced` y `Paid` (`TimeEntryBilling.BilledStatuses`) en la moneda del
  proyecto, de cualquier `Kind`. Los de otra moneda salen en `otherCurrencyRevenue`.
- `ProjectCharge.Concept` es el nombre congelado del hito («Anticipo»), «Soporte», «Horas trabajadas» o «Fuera del alcance cotizado». Dos cobros por horas comparten concepto: los distingue
  `Number`, el consecutivo de la empresa.
- Sólo hay un borrador abierto por proyecto, de cualquier tipo (índice `IX_project_charges_open_draft`). Un proyecto puede tener varios cobros `OutOfScope`: cada uno toma las horas que quedaron
  sin cobrar. El consecutivo se asigna al crear el borrador, así que el borrador abierto es siempre el `OutOfScope` no anulado de mayor número.
- Un cobro `OutOfScope` sólo se crea en un proyecto por cotización (`projects.charge.mode_invalid` en los demás).
- El margen de una fase es `null` si no está `Done`, si no tiene valor o si tiene minutos sin costo. El de una persona es `null` sin tarifa o con minutos sin costo.
- `marginPercent` de la raíz es `margin / revenue × 100`, a dos decimales y con el medio alejándose de cero, y `null` con `revenue` 0.

### 2.3 Piezas

| Pieza | Capa y patrón | Qué hace |
| --- | --- | --- |
| `ProjectProfitabilityCalculator` | `P.Domain`, función pura | Calcula los campos nuevos. Sigue siendo el único sitio que calcula rentabilidad |
| `ProjectChargeTotals.BilledIn` | `P.Domain` | Los cobros que suman en una moneda. Comparte con `Billed` la única regla de «este cobro suma» |
| `RevenueCharge`, `MemberTotals` | `P.Domain/ProjectProfitability.cs`, records del resultado | Un cobro de `revenue` y los totales de «Por persona» |
| `RevenueChargeDto`, `MemberTotalsDto` y los campos nuevos | `P.Application/ProjectProfitability.cs`, DTO | El contrato, con el motivo BFF de cada campo en su comentario |
| `GetProjectProfitabilityHandler.ToDto` | `P.Application` | Sólo copia; los enums viajan con su nombre |

La ruta, el permiso, los puertos, los repositorios y los registros no cambian. Sin tablas, migración ni escrituras.

```csharp
// P.Domain/ProjectChargeTotals.cs
/// Los cobros que suman en Charged de esa moneda, por número.
public static IReadOnlyList<ProjectCharge> BilledIn(IEnumerable<ProjectCharge> charges, string currency);
private static bool IsBilled(ProjectCharge charge);   // la usan Billed y BilledIn

// P.Domain/ProjectProfitability.cs — los parámetros nuevos van al final de cada record
public sealed record RevenueCharge(Guid ChargeId, long Number, ProjectChargeKind Kind, string Concept, decimal Value);
public sealed record MemberTotals(decimal? ValueAtRate, decimal? Margin);
// PhaseProfitability(…, int MinutesWithoutCost, decimal? MarginPercent, int? MinutesOverEstimate)
// OutOfScopeProfitability(…, int MinutesWithoutCost, ProjectChargeStatus? ChargeStatus)
// ProjectProfitability(…, IReadOnlyList<MemberProfitability> Members, IReadOnlyList<RevenueCharge> RevenueCharges, MemberTotals MemberTotals)

private static decimal? PercentOf(decimal? margin, decimal? basis);   // la usan la raíz y las fases

// P.Application/ProjectProfitability.cs
public sealed record RevenueChargeDto(Guid ChargeId, long Number, string Kind, string Concept, decimal Value);
public sealed record MemberTotalsDto(decimal? ValueAtRate, decimal? Margin);
```

### 2.4 El porcentaje de una fase (CA-1)

`byPhase[].marginPercent` = `margin / value × 100`, con la misma función que la raíz: dos decimales, el medio alejándose de cero. Puede ser negativo.

- `null` cuando `margin` es `null`: no se repiten sus condiciones, se mira el margen ya calculado.
- `null` también cuando `value` es 0 (por ejemplo, una fase por lo ejecutado con sólo horas no facturables): no hay contra qué. El margen sí sale. Es la regla de la raíz con `revenue` 0.

### 2.5 Los minutos sobre el estimado (CA-2)

`byPhase[].minutesOverEstimate` = `max(0, minutes − estimatedMinutes)`, con los dos valores de la misma fila: cuenta todas las horas de la fase, facturables o no, y ninguna de historias fuera
del alcance.

- `null` sin `estimatedMinutes` (épica creada en el proyecto, proyecto en blanco): no hay con qué comparar.
- `0` si hay estimado y no se supera, también si es igual.
- Un estimado de 0 minutos es un estimado: todo lo registrado lo supera.
- No depende del estado de la fase: una en curso ya puede haberse pasado.

### 2.6 Los totales de «Por persona» (CA-3)

`byMemberTotals`, siempre presente:

- **`valueAtRate`**: la suma de `byMember[].valueAtRate`; `null` si alguna fila lo tiene en `null`.
- **`margin`**: la suma de `byMember[].margin`; `null` si alguna fila lo tiene en `null`, sea por tarifa o por minutos sin costo.
- Sin filas, los dos son 0.

Un total a medias engaña: es el criterio que ya usan el valor de una fase por lo ejecutado y el margen de cada persona. La pantalla sabe por qué falta: la fila que lo causa trae `null`, y
`minutesWithoutCost` dice cuántos minutos no tienen costo. `valueAtRate` y `margin` se anulan por separado: una persona con tarifa y sin costo deja el primero.

`margin` compara la tarifa con el costo; **no** es el `margin` de la raíz, que compara lo cobrado. El total de minutos y el de costo de la tabla no se agregan: son `minutes` y `cost` de la
raíz, que ya cuadran con `byMember`.

### 2.7 Los cobros de `revenue` (CA-4)

`revenueCharges[]`: `{ chargeId, number, kind, concept, value }`, un elemento por cobro que suma en `revenue`, por `number` ascendente. `value` es la `Base`, antes de IVA.

- Son exactamente los de `Own.Charged`: `Confirmed`, `Invoiced` o `Paid`, en la moneda del proyecto y de cualquier `kind`. La suma de `value` es `revenue`. Los `Draft` y los `Voided` no salen.
- Los de otra moneda no salen: siguen sólo en `otherCurrencyRevenue`.
- Un cobro con base 0 (un cobro por horas que el anticipo cubrió entero) sí sale: está cobrado y no rompe la suma.
- Vacío con `revenue` sin cobros. Un hito marcado dos veces no se repite: el primero está anulado.
- El texto «Anticipo y Hito 2» lo arma la pantalla con `concept`; el backend no manda la frase unida.

### 2.8 El estado del cobro fuera del alcance (CA-5)

`outOfScope.chargeStatus`: el `status` del cobro `OutOfScope` **no anulado** de mayor `number`, por nombre (`Draft`, `Confirmed`, `Invoiced`, `Paid`), o `null` si no hay ninguno.

| Cobros `OutOfScope` | `chargeStatus` |
| --- | --- |
| Ninguno, o todos anulados | `null` |
| Un borrador | `Draft` |
| Uno pagado y después un borrador con horas nuevas | `Draft`: es lo que queda por hacer |
| Uno confirmado y otro posterior anulado | `Confirmed` |

Un anulado no cuenta porque soltó sus horas: están otra vez sin cobrar. El detalle de varios cobros ya está en `GET …/billing`, y los que suman salen en `revenueCharges` con `kind: "OutOfScope"`.

Esto reemplaza la parte de D-4 de la 673 que dejaba el estado del cobro sólo en `GET …/billing`: la tarjeta 745 lo pide aquí. `outOfScope` sigue sin margen.

### 2.9 Contrato

`GET /api/v1/tenants/{tenantId}/projects/{id}/profitability` → 200. Campos nuevos, todos aditivos:

| Campo | Tipo | `null` cuando |
| --- | --- | --- |
| `revenueCharges[]` | `{ chargeId: guid, number: entero, kind: texto, concept: texto, value: decimal }` | nunca; `[]` sin cobros |
| `byPhase[].marginPercent` | decimal o `null` | `margin` es `null` o `value` es 0 |
| `byPhase[].minutesOverEstimate` | entero o `null` | `estimatedMinutes` es `null` |
| `outOfScope.chargeStatus` | texto o `null` | no hay cobro `OutOfScope` sin anular |
| `byMemberTotals` | `{ valueAtRate, margin }`, decimales o `null` | el objeto nunca; cada valor, si una fila no lo tiene |

`kind`: `Milestone`, `Support`, `Executed`, `OutOfScope`. `chargeStatus`: `Draft`, `Confirmed`, `Invoiced`, `Paid`.

```json
{
  "currency": "COP",
  "agreed": 12000000,
  "revenue": 9000000,
  "cost": 165000,
  "margin": 8835000,
  "marginPercent": 98.17,
  "minutes": 150,
  "minutesWithoutCost": 0,
  "otherCurrencyRevenue": [],
  "byPhase": [
    {
      "epicId": "01900000-0000-7000-8000-0000000000e1", "name": "Descubrimiento", "minutes": 90, "estimatedMinutes": 60,
      "value": 500000, "cost": 95000, "margin": 405000, "status": "Done", "minutesWithoutCost": 0,
      "marginPercent": 81.00, "minutesOverEstimate": 30
    }
  ],
  "outOfScope": { "minutes": 60, "value": 100000, "cost": 70000, "minutesWithoutCost": 0, "chargeStatus": "Draft" },
  "byMember": [
    {
      "memberId": "01900000-0000-7000-8000-0000000000b1", "name": "Walter", "roleName": "Desarrollo", "minutes": 150,
      "valueAtRate": 250000, "cost": 165000, "margin": 85000, "minutesWithoutCost": 0
    }
  ],
  "revenueCharges": [
    { "chargeId": "01900000-0000-7000-8000-0000000000c1", "number": 14, "kind": "Milestone", "concept": "Anticipo", "value": 4000000 },
    { "chargeId": "01900000-0000-7000-8000-0000000000c2", "number": 17, "kind": "Milestone", "concept": "Entrega de Descubrimiento", "value": 5000000 }
  ],
  "byMemberTotals": { "valueAtRate": 250000, "margin": 85000 }
}
```

No cambian los campos actuales (nombre, valor ni nulos), el permiso `projects.billing.manage` en sus dos capas ni los errores: 403 `authorization.denied` o `tenancy.module_not_enabled`, y
404 `projects.project.not_found` (CA-6).

**Motivo BFF, en el comentario de cada DTO:**

- `marginPercent` de la fase: el porcentaje lleva el redondeo y el nulo del de la raíz; calculado en la pantalla podría diferir.
- `minutesOverEstimate`: la pantalla lo muestra como texto, y qué horas cuentan lo decide el backend.
- `byMemberTotals`: cuándo un total queda incompleto es una regla, no una suma; y dice que su `margin` no es el del proyecto y que minutos y costo están en la raíz.
- `revenueCharges`: nombra lo que hay detrás de `revenue` sin que la pantalla repita qué estados y qué moneda suman.
- `chargeStatus`: evita pedir `GET …/billing` y elegir entre varios cobros. El comentario actual de `OutOfScopeProfitabilityDto` («sin margen ni estado») se corrige.

### 2.10 Decisiones tomadas

Decisión tomada: los nombres son `byPhase[].marginPercent`, `byPhase[].minutesOverEstimate`, `outOfScope.chargeStatus`, `byMemberTotals` y `revenueCharges`; alternativa: otros nombres o los totales sueltos en la raíz; se deshace con: renombrarlos en el DTO antes de que el frontend los consuma.
Decisión tomada: el porcentaje de una fase con `value` 0 es `null`; alternativa: 0 o −100; se deshace con: cambiar esa condición en `PercentOf`.
Decisión tomada: `minutesOverEstimate` es `null` sin estimado y 0 cuando no se supera; alternativa: `null` en los dos casos; se deshace con: una condición en el cálculo.
Decisión tomada: el total de margen de «Por persona» es la suma de los márgenes de las filas, distinta del `margin` del proyecto; alternativa: repetir ahí el margen del proyecto; se deshace con: cambiar la suma en el cálculo.
Decisión tomada: un total por persona es `null` si alguna fila no tiene ese dato; alternativa: sumar sólo las filas que lo tienen; se deshace con: quitar esa condición.
Decisión tomada: `revenueCharges` trae los mismos cobros que suma `revenue`, también los de base 0, por número ascendente y sin los de otra moneda; alternativa: listar también los de otra moneda, con su moneda; se deshace con: cambiar el filtro de `BilledIn`.
Decisión tomada: `chargeStatus` es el del cobro fuera del alcance no anulado más reciente; alternativa: una lista con todos los cobros fuera del alcance; se deshace con: cambiar el campo por la lista.

### 2.11 Alternativas descartadas

- **Camino corto: que el frontend los calcule o los saque de `GET …/billing`.** Repetiría qué estados y monedas suman, el redondeo y los nulos, y contradice la tarjeta.
- **Camino corto: calcular los campos en `ToDto`.** El handler sólo arma; las reglas quedarían en la capa equivocada y en dos sitios.
- **Camino corto: filtrar los cobros por estado y moneda dentro del calculador.** Sería una segunda copia de la regla de `ProjectChargeTotals`, y la lista podría dejar de cuadrar con `revenue`.
- **Meter la lista de cobros en `ProjectCurrencyTotals`.** Lo usa también el plan de cobro, que no la necesita, y su igualdad por valor dejaría de servir.
- **Mandar el texto «Anticipo y Hito 2» ya unido.** Es redacción, y la pantalla no podría enlazar cada cobro.
- **Agregar el estado de cada cobro a `revenueCharges`.** Nadie lo pidió y ya sale de `GET …/billing`.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| --- | --- |
| `BilledIn` y la regla compartida | `Billed` y `ByCurrency` en `P.Domain/ProjectChargeTotals.cs` |
| `PercentOf` | `MarginPercent` de la raíz en `P.Domain/ProjectProfitability.cs`, que pasa a usarla |
| Total `null` si falta una parte | `BillableValue` en `P.Domain/ProjectProfitability.cs` |
| El cobro más reciente de los suyos | `LatestOfMilestone` y `LatestOfSupport` en `P.Application/ProjectChargeComposer.cs` |
| Records nuevos del resultado y su DTO | `CurrencyRevenue` en `P.Domain/ProjectProfitability.cs` y `CurrencyRevenueDto` en `P.Application/ProjectProfitability.cs` |
| Pruebas del cálculo | `T.UnitTests/ProjectProfitabilityCalculatorTests.cs` |
| Prueba de la suma por moneda | `T.UnitTests/ProjectChargeTotalsTests.cs` |
| Prueba del handler | `T.UnitTests/ProjectProfitabilityHandlerTests.cs` |
| Afirmaciones HTTP | `T.IntegrationTests/ProjectProfitabilityApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el BFF decide por la pantalla y el motivo se escribe en el DTO; los enums viajan con su nombre; TDD con RED y GREEN; el implementador no corre el gate; los `.cs` se editan con la
  herramienta de edición; un comentario que se dirige al lector tutea.
- `.claude/rules/projects.md`: la rentabilidad se calcula sólo en `ProjectProfitabilityCalculator` y no se guarda; los totales suman lo ya redondeado; los márgenes no cuadran entre sí y no se
  «arreglan»; los totales de cobros por moneda salen de `ProjectChargeTotals` y un monto de otra moneda no se suma ni se convierte.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica nueva y los mapeos van en pruebas unitarias; un host con Postgres, sólo para la base o el HTTP. Por eso no nace ninguna prueba de
  integración: se amplían dos.

## 5. Archivos

Crear: ninguno de código.

Modificar:

- `P.Domain/ProjectChargeTotals.cs`: `IsBilled` y `BilledIn`; el comentario de la clase dice que la rentabilidad también lista con ella.
- `P.Domain/ProjectProfitability.cs`: `RevenueCharge`, `MemberTotals`, los campos nuevos de los records, `PercentOf` y el cálculo.
- `P.Application/ProjectProfitability.cs`: los DTO con su motivo y `ToDto`.
- `T.UnitTests/ProjectChargeTotalsTests.cs`: `BilledIn`.
- `T.UnitTests/ProjectProfitabilityCalculatorTests.cs`: las reglas nuevas.
- `T.UnitTests/ProjectProfitabilityHandlerTests.cs`: los enums por nombre.
- `T.IntegrationTests/ProjectProfitabilityApiTests.cs`: afirmaciones nuevas en dos pruebas que ya existen.
- `README.md`, «Proyectos (rentabilidad)»: el cuerpo, las reglas de los campos nuevos y la frase «sin margen ni estado», que deja de ser cierta.
- `.claude/rules/projects.md`: en la regla de la rentabilidad, que `revenueCharges` sale de `ProjectChargeTotals.BilledIn` y que su suma es `revenue`.

`docs/estado.md` se actualiza en `develop`, al mergear.

## 6. Pasos

Bloque único, un implementador. El RED de los pasos 1 a 6 es de compilación: basta la salida del build, sin contenedores. Los esperados son literales resueltos a mano.

1. **Los cobros que suman (CA-4).** `ProjectChargeTotalsTests.TheBilledChargesOfACurrencyAddUpToItsTotal`: con números 5 a 1 en ese orden, COP `Paid` 1.000.000, COP `Confirmed` 500.000, USD
   `Paid` 300, COP `Voided` 70.000 y COP `Draft` 0. `BilledIn(…, "COP")` devuelve los números 4 y 5, en ese orden, y sus bases suman 1.500.000, lo mismo que `Own.Charged`. El ayudante `Charge`
   gana el número; el borrador sale de `ProjectCharge.StartOutOfScopeDraft`.

   Cambio: `IsBilled`, usada por `Billed`, y `BilledIn`.
2. **`revenueCharges` (CA-4).** `ProjectProfitabilityCalculatorTests`:
   - `TheRevenueSaysWhichChargesItComesFrom`: un hito «Anticipo» `Paid` de 4.000.000 (número 1), uno por horas `Confirmed` de base 0 (2), uno fuera del alcance `Invoiced` de 100.000 (3), un hito
     `Voided` (4) y un hito en USD `Paid` de 40 (5). La lista es 1, 2 y 3, cada uno con su id, `kind`, concepto y valor; `Revenue` es 4.100.000 y el de USD sólo está en `OtherCurrencyRevenue`.
   - `WithoutChargesTheRevenueListIsEmpty`.

   Cambio: `RevenueCharge` y el campo, desde `BilledIn`.
3. **Porcentaje de la fase (CA-1).**
   - `APhasePercentIsItsMarginOverItsValue`: «Construcción» hecha, con 60 minutos de Ana a costo 65.000 y valor 900.000, da margen 835.000 y 92,78. Con las historias sin terminar, `null`.
   - `ThePhasePercentRoundsAwayFromZero`: valor 80.000 y costo por hora 79.900 dan 0,13; con 80.100, −0,13.
   - `APhaseWorthNothingHasNoPercent`: por lo ejecutado (`quoted` en `null`), fase hecha con una hora no facturable: `Value` 0, `Margin` −65.000 y porcentaje `null`.

   Cambio: `PercentOf`, usada también por la raíz. `TheMarginPercentHasTwoDecimals` y `WithoutRevenueThereIsNoPercent` siguen en verde sin tocarlas.
4. **Minutos sobre el estimado (CA-2).**
   - `APhaseSaysHowManyMinutesItWentOver`: «Descubrimiento» está estimada en 210 minutos; con 215, en curso, da 5; con 210, 0; sin horas, 0.
   - `OutOfScopeHoursDoNotGoOverTheEstimate`: «Construcción» (480) con 480 minutos cotizados y 60 de una historia fuera del alcance en la misma épica da 0.
   - `APhaseWithoutAnEstimateHasNothingToGoOver`: un proyecto en blanco con 30 minutos da `null`.

   Cambio: el campo en `PhaseOf`.
5. **Totales por persona (CA-3).** Con una hora de cada persona:
   - `TheMemberTotalsAddUpTheirRows`: Ana (100.000 a tarifa, 65.000 de costo) y Beto (90.000 y 40.000), con un cobro de 1.000.000: 190.000 y 85.000, mientras `Margin` del proyecto es 895.000.
   - `AMemberWithoutARateLeavesTheTotalsEmpty`: Ana y Carla, sin rol: los dos `null`.
   - `AMemberWithoutACostOnlyLeavesTheMarginEmpty`: Ana y Dora (80.000 a tarifa, sin costo): 180.000 y `null`.
   - `WithoutHoursTheMemberTotalsAreZero`.

   Cambio: `MemberTotals`, desde las filas ya calculadas.
6. **Estado del cobro y nombres (CA-5).**
   - `ProjectProfitabilityCalculatorTests.TheOutOfScopeRowCarriesTheStateOfItsCharge`, una teoría con las filas de la tabla de §2.8 y además `Confirmed`, `Invoiced` y `Paid` solos. Un hito en
     `Paid` con número mayor no cuenta, y el resultado no depende del orden de la lista.
   - `ProjectProfitabilityHandlerTests.TheChargesTravelByName`: con un hito `Confirmed` y un borrador fuera del alcance guardados, el DTO trae `Kind` `"Milestone"` y `ChargeStatus` `"Draft"`; con los
     cobros vacíos, `ChargeStatus` `null` y `RevenueCharges` vacío.

   Cambio: el campo en `OutOfScopeOf` (que recibe los cobros), los DTO con sus motivos y `ToDto`. `ItAsksTheSameNumberOfQueriesForAnySize` y `WithoutBillingManageNothingIsRead` siguen en verde
   **sin tocarlas**: no hay lecturas nuevas.
7. **HTTP (CA-1 a CA-6).** En `ProjectProfitabilityApiTests`, sin quitar ni cambiar ninguna afirmación actual:
   - `AFixedProjectComparesItsChargesWithItsCost`: `revenueCharges` trae un solo cobro, `Milestone`, «Entrega de Descubrimiento», 5.000.000, con el `chargeId` y el `number` que devolvió marcarlo; el
     cierre anulado no sale. «Descubrimiento» da `marginPercent` 96,15 y `minutesOverEstimate` 0; «App móvil», `marginPercent` `null`. `outOfScope.chargeStatus` es `null`. `byMemberTotals` va en
     `null` y `null`, porque Lina no tiene rol.
   - `ABlankProjectHasNothingAgreed`: `revenueCharges` `[]`, `minutesOverEstimate` `null` en la fila suelta y `byMemberTotals` 120.000 y 60.000.

   El RED se ve antes del paso 6 o quitando un campo de `ToDto`; se corren filtradas por nombre. `ItIs403WithoutBillingManageAndForAnotherTenant` sigue en verde sin tocarla.
8. **Documentación:** README y regla.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 3, 7 |
| CA-2 | 4, 7 |
| CA-3 | 5, 7 |
| CA-4 | 1, 2, 6, 7 |
| CA-5 | 6, 7 |
| CA-6 | 3, 6, 7 |

## 7. Atajos prohibidos

- Escribir otra vez los estados o la moneda que suman fuera de `ProjectChargeTotals`.
- Calcular un campo nuevo en `ToDto`, en el endpoint o en el repositorio.
- Sumar `decimal?` con `Sum` sin mirar los nulos: LINQ los salta y el total queda a medias sin avisar.
- Copiar el redondeo del porcentaje en vez de compartir `PercentOf`, o repetir en el porcentaje las condiciones del margen.
- Devolver el margen del proyecto como total de «Por persona», o ajustar un margen para que cuadren.
- Tomar el primer cobro `OutOfScope` de la lista confiando en el orden de la consulta, o mirar sólo si hay borrador.
- Agregar una lectura, o llamar a `ProjectChargeComposer` o a `GET …/billing` por dentro.
- Cambiar una prueba o una afirmación que ya existe para que pase, o calcular el esperado con el código que se prueba.

## 8. Lo que queda al criterio del implementador

- La estructura interna del cálculo y los nombres de los ayudantes privados.
- Si `MemberTotals` se arma en un método propio o dentro de `Compute`.
- Los parámetros nuevos de los ayudantes de prueba, mientras los casos actuales no cambien.
- El texto exacto de los comentarios de los DTO, mientras digan el motivo de §2.9, y el del README.
