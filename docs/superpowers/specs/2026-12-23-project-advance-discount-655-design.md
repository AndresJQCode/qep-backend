# 655 — Proyectos: descontar el anticipo en los cobros por horas

- Tarjeta: 655, <https://trello.com/c/T4jxZctS>. Rebanada 11 de 21. Habilita <https://trello.com/c/VjQmQvKk>; la 653 (<https://trello.com/c/1WpNezDr>) ya está en `develop`.
- Rama: `feature/project-advance-discount-655`, desde `develop` `59d8d82ef`.

En las rutas de este documento, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

En un proyecto por lo ejecutado, el anticipo ya pagado se descuenta de los cobros siguientes hasta agotarse.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa 16 (CobroMes)
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

Del recorrido de la necesidad: «CobroMes (16): borrador por lo ejecutado: horas con rol, tarifa e IVA, anticipo, estimado por fase y total. Se desmarca lo que no va y se confirma.»

Criterios de aceptación (copiados de la tarjeta; el número es para citarlos):

- (CA-1) Se descuenta todo lo disponible hasta agotarlo; el cobro nunca queda negativo.
- (CA-2) Se reparte en proporción a la base gravada y la exenta, exacto al centavo, y el IVA se calcula sobre lo que queda.
- (CA-3) El ejemplo de la mesa 16 es una prueba: horas 480.000 gravadas al 19 % y 5.280.000 exentas, anticipo 4.000.000 → descuento 333.333 y 3.666.667, bases 146.667 y 1.613.333, subtotal 1.760.000, IVA 27.867, total 1.787.867.
- (CA-4) Sólo se descuenta un anticipo pagado.
- (CA-5) Anular un corte devuelve al saldo lo que había descontado.

Contrato aprobado por el owner (2026-12-22): bajo `/api/v1/tenants/{tenantId}`, con `projects.billing.manage`.

- `GET /projects/{id}/billing` y `GET /projects/{id}/charges/{chargeId}` suman `advance` {`received`, `receivedOn`, `applied`, `appliedHere`, `balance`}; `null` = no hay anticipo.
- Lo que no cambia: en «por cotización» el anticipo es un hito más y no se descuenta.
- Dinero antes de IVA, salvo `taxAmount` y `total`.

Fuera de esta rebanada: el cobro fuera del alcance (16). Atajos aprobados por el owner: ninguno.

## 2. Diseño

### 2.1 Términos

- **Anticipo** (`Advance`): **Hito** que se cobra al aprobar la cotización; en **Por lo ejecutado** se descuenta de los cobros siguientes. Evitar: abono, cuota inicial. nuevo
- **Cobro** (`ProjectCharge`), **Corte** (`BillingCut`), **Hito** (`ProjectMilestone`) y **Por lo ejecutado** (`Executed`), como en `docs/glosario.md`, que no se edita en la rama.

En este documento, «cobro vigente» es uno `Confirmed`, `Invoiced` o `Paid` (`TimeEntryBilling.BilledStatuses`). «Anticipo pagado» es un cobro `Paid` de un hito `Approval`.

### 2.2 Lo verificado en el código

- Con `Executed`, el plan de pagos admite **un solo** hito y tiene que ser `Approval` (`ProjectMilestoneAllocation.Validate`). `ProjectsBillingPlan.AdvanceMilestones` ya lo da. `IX_project_charges_live_milestone` deja un solo cobro vivo por hito: hay a lo sumo un anticipo pagado por proyecto.
- El hito se cobra como cualquier otro: `Confirmed` → `Invoiced` → `Paid`, con sus montos congelados y su propio IVA. Un proyecto en blanco no tiene hitos.
- El borrador no guarda montos: los calcula `ChargeDraftCalculator` al leer. Confirmar los congela (`ProjectCharge.Confirm`).
- Hay un solo borrador abierto por proyecto (`IX_project_charges_open_draft`), así que nunca hay dos borradores repartiéndose el mismo saldo.
- Hoy nada impide quitarle el pago al anticipo (`DELETE …/payment`) después de haberlo descontado. Anularlo o quitarle la factura estando pagado ya es 422 `projects.charge.paid`.
- Todo el módulo redondea a **dos decimales en cualquier moneda** (`HourValue`, `TaxesOf`, columnas `numeric(18,2)`): COP también lleva centavos. No hay redondeo por moneda.
- El corte mensual (653) crea un `Draft` con `ProjectChargeWriter.StartDraft` y no calcula montos.
- `OrdersReportSource` suma `base` y `tax_amount` de los cobros facturados y pagados. La factura electrónica de un cobro (675) existe en el dominio de Facturación, pero ninguna ruta la crea todavía.

### 2.3 Piezas

| Pieza | Capa | Qué hace |
| --- | --- | --- |
| `CentDistribution.Distribute` | `BuildingBlocks.Domain/Pricing` | El reparto en centavos por mayor residuo que hoy vive en `ProjectPricingMath` (Quotations). Se **mueve**, no se copia: Projects no referencia Quotations. |
| `ProjectAdvanceFunds`, `ProjectAdvance.FundsOf` e `IsInUse` | `P.Domain` | La única regla de recibido, aplicado y saldo, y de si un anticipo ya se descontó. Funciones puras sobre los cobros del proyecto. |
| `ChargeDraftCalculator` (crece) | `P.Domain` | Recibe lo disponible, decide cuánto se descuenta, lo reparte y calcula el IVA de lo que queda. |
| `ProjectCharge.AdvanceApplied`, `AdvanceChargeId`, `HoldAsAdvance` | `P.Domain` | Lo descontado, congelado al confirmar, y de qué cobro salió. |
| `ProjectChargeDraftReader`, `ProjectChargeDraftWriter`, `ProjectChargeWriter`, los composers | `P.Application` | Leen los fondos, sostienen el anticipo al confirmar, impiden quitar su pago y arman `advance`. |
| `ProjectAdvanceDto` | `P.Application` | El objeto del contrato. |
| Migración `AddProjectChargeAdvance` | `P.Infrastructure` | Dos columnas aditivas en `project_charges`. |

### 2.4 Recibido, aplicado y saldo

```csharp
// P.Domain/ProjectAdvance.cs
public sealed record ProjectAdvanceFunds(Guid? ChargeId, long ChargeVersion, decimal Received, DateOnly? ReceivedOn, decimal Applied)
{
    public decimal Available => Math.Max(0m, Received - Applied);
}

// null: no es Executed o el plan no tiene hito de anticipo.
public static ProjectAdvanceFunds? FundsOf(
    ProjectBillingMode mode, IReadOnlyCollection<Guid> advanceMilestoneIds, IReadOnlyCollection<ProjectCharge> charges, Guid? exceptChargeId);

public static bool IsInUse(Guid advanceChargeId, IEnumerable<ProjectCharge> charges);
```

- `Received` es la `Base` congelada del cobro `Paid` del hito de anticipo (antes de IVA) y `ReceivedOn`, su `PaidOn`. Pendiente, cobrable o facturado sin pagar: `0`, `null` y `ChargeId` nulo (CA-4). No importa si la cotización **exigía** el anticipo ni si se quitó la exigencia: eso es del tablero (638), no del dinero.
- `Applied` suma `AdvanceApplied` de los cobros vigentes, menos `exceptChargeId`. Un anulado no suma, y así vuelve al saldo sin otro paso (CA-5). El saldo **no se guarda**: se deriva, como el anticipo pendiente de la 638.
- `IsInUse`: algún cobro vigente tiene ese `AdvanceChargeId`.

Los fondos se arman con **una sola consulta** (`ListByProjectAsync`), que es una foto consistente del pago y de lo aplicado. `ChargeId` y `ChargeVersion` son los del anticipo en esa foto (§2.7).

### 2.5 El descuento y el reparto (CA-1, CA-2, CA-3)

`ChargeDraftCalculator.Compute` recibe `decimal advanceAvailable`, sin valor por defecto (un 0 callado cobraría de más). Sobre las líneas **incluidas**:

1. `AdvanceApplied = min(advanceAvailable, Σ valor de las líneas)`. El cobro nunca queda negativo.
2. Se agrupa por tipo de servicio, como hoy, ordenado por tasa descendente y después por id del tipo. El orden es fijo porque decide los empates.
3. `CentDistribution.Distribute(AdvanceApplied, bases)`: cada base toma el piso en centavos de su cuota y los centavos que sobran van de a uno a las de mayor fracción; a igual fracción, a la última, que es lo exento. La suma es exacta y ninguna base recibe más de lo que vale.
4. El IVA de cada tipo es `redondeo(base que queda × tasa)`, a dos decimales y alejándose de cero, y se suma por tasa. Sin anticipo da exactamente lo de hoy.
5. `Amounts` es lo que queda: `Base`, `TaxableBase`, `ExemptBase` y `TaxAmount`. Una tasa que quedó en 0 conserva su fila en `taxes[]`.

```csharp
public static ProjectChargeDraft Compute(IReadOnlyList<ClaimedHour> hours, IReadOnlySet<Guid> excluded, ProjectMemberRates rates,
    IReadOnlyDictionary<Guid, ChargeServiceType> serviceTypes, bool itemizesVat, DateOnly periodFrom,
    IReadOnlyList<ChargePhaseInput> phases, decimal advanceAvailable);
public static IReadOnlyList<ChargeDraftTax> TaxesOf(IEnumerable<ChargeDraftLine> includedLines, decimal advanceApplied);
// ProjectChargeDraft suma `decimal AdvanceApplied` al final.
```

**El CA-3 a mano.** La base gravada es 480.000 de 5.760.000, un doceavo.

| | Al centavo (lo que se guarda y viaja) | En pesos (CA-3) |
| --- | --- | --- |
| Descuento gravado: 4.000.000 ÷ 12 = 333.333,333… | 333.333,33 | 333.333 |
| Descuento exento: 3.666.666,666… (fracción mayor: recibe el centavo) | 3.666.666,67 | 3.666.667 |
| Base gravada | 146.666,67 | 146.667 |
| Base exenta | 1.613.333,33 | 1.613.333 |
| Subtotal | 1.760.000,00 | 1.760.000 |
| IVA: 146.666,67 × 19 % = 27.866,6673 | 27.866,67 | 27.867 |
| Total | 1.787.866,67 | 1.787.867 |

Las cifras del CA-3 son las del centavo mostradas en pesos enteros. Redondear al peso al calcular no las reproduce: el IVA de 146.667 sería 27.866,73 y habría que redondearlo también, contra el «exacto al centavo» del CA-2 y contra los centavos que las horas ya llevan en COP. La prueba afirma las dos columnas.

**Qué no se descuenta.** `lines[].value`, `phases[].thisCharge` y `phases[].billed` siguen siendo el trabajo hecho, sin descontar: el estimado se compara con trabajo, no con caja. Por eso la suma de `thisCharge` es `charge.base + advance.appliedHere`.

### 2.6 Cuándo se congela

- **Borrador:** se calcula en cada lectura con lo incluido y el saldo de ese momento. Desmarcar horas, pagar el anticipo o quitarle el pago lo mueve sin otro paso. Un borrador no reserva saldo.
- **Confirmar:** `ProjectCharge.Confirm` escribe los montos ya descontados, `AdvanceApplied` y `AdvanceChargeId`. Desde ahí no cambia: pagar el anticipo después lo descuenta del cobro siguiente. `taxes[]` del cobro confirmado sale de sus líneas congeladas y `AdvanceApplied` con la misma `TaxesOf`.
- **Anular:** el cobro conserva `AdvanceApplied` como historial (explica su base) y deja de contar.
- **Cobros confirmados antes de este cambio:** quedan con 0 descontado y los mismos montos. Si su anticipo ya estaba pagado, el saldo completo está disponible para el siguiente cobro.
- **Corte mensual (653):** nace un `Draft` y pasa por el mismo cálculo. No cambia código, sólo se agrega su prueba.

```csharp
public IReadOnlyList<ProjectChargeLine> Confirm(ProjectChargeDraft draft, ProjectChargeIssuer issuer, Guid? advanceChargeId, DateTimeOffset now);
public void HoldAsAdvance(DateTimeOffset now);                       // el anticipo pagado que se descuenta: sube su Version
public bool RemovePayment(bool advanceInUse, DateTimeOffset now);    // en uso: 422 projects.charge.advance_applied
```

`Confirm` con `AdvanceApplied > 0` y sin `advanceChargeId` es un error de programación (`ArgumentException`); con 0 descontado guarda `null`. `HoldAsAdvance` sobre un cobro que no está `Paid` lanza `InvalidOperationException`.

### 2.7 Concurrencia

El módulo ya protege las horas subiendo su `Version` (`HoldTimeEntry`). El anticipo se protege igual: **confirmar con descuento sube la `Version` del cobro del anticipo en el mismo guardado**.

`ProjectChargeDraftWriter.ConfirmAsync`, si `view.Draft.AdvanceApplied > 0`, busca el anticipo con seguimiento por `ProjectChargeWriter.FindExpectedAsync`, con el `ChargeId` y la `ChargeVersion` de la foto, y llama `HoldAsAdvance`.

| Carrera | Qué pasa |
| --- | --- |
| Quitar el pago del anticipo contra confirmar | Las dos escriben la fila del anticipo: gana una y la otra recibe 412 `concurrency.conflict`. Nunca queda descontado un anticipo sin pagar. |
| Pagar el anticipo mientras se confirma | Si confirmar leyó antes del pago, no descuenta nada y el saldo queda para el siguiente cobro: es lo mismo que confirmar primero. |
| Dos confirmaciones | Son del mismo borrador (sólo hay uno abierto): las separa la `Version` del cobro, como hoy. |
| Anular un corte mientras se confirma otro cobro | Confirmar ve lo aplicado antes o después de anular. En el peor caso descuenta menos y el saldo queda disponible; nunca de más. Anular no toca la fila del anticipo. |

No se toma el candado del consecutivo: aquí no nace ningún cobro (regla de la 651). Un efecto visible: tras confirmar, la `version` del anticipo es otra, y quien tenga la pantalla vieja recibe 412 al corregir su pago y recarga.

### 2.8 Quitar el pago de un anticipo ya descontado

Con el anticipo en uso, `DELETE …/payment` responde **422 `projects.charge.advance_applied`** y no cambia nada. Sin esa regla, los cobros vigentes quedarían descontando dinero que nadie recibió (CA-4). La salida es anular antes los cobros que lo descontaron, quitándoles pago y factura si los tienen. Corregir la fecha o la nota del pago sigue libre.

El orden de errores no cambia: el estado se mira primero (facturado sin pago, 200 sin cambios; sin factura, `not_invoiced`). `allowedActions` del anticipo en uso deja de ofrecer `RemovePayment`. El agregado no conoce los demás cobros, así que el dato entra como argumento (como `advancePending` en `Project.MoveStory`) y el composer lo cruza, igual que hace con «el más reciente de su hito». El handler y el composer usan `ProjectAdvance.IsInUse`.

### 2.9 Cuando el anticipo cubre todo el cobro

El cobro queda en base, IVA y total 0. **Se confirma igual** (tiene líneas incluidas): así consume sus horas y el saldo. Después sigue el mismo ciclo: facturar y pagar se permiten y no se exigen. No nace un estado nuevo ni se paga solo. «Vacío» (`projects.charge.empty`) sigue siendo «sin líneas incluidas», no «total 0».

### 2.10 Contrato

`advance` va en la raíz de `ProjectBillingDto` y de `ProjectChargeDetailDto`:

| Campo | `GET …/billing` | `GET …/charges/{chargeId}` |
| --- | --- | --- |
| `received` | Base del anticipo pagado; `0` si no se ha pagado | Igual |
| `receivedOn` | Fecha del pago; `null` si no se ha pagado | Igual |
| `applied` | Lo descontado en todos los cobros vigentes | Lo descontado en los **demás** cobros vigentes |
| `appliedHere` | `null`: el plan no es un cobro | Lo que descuenta este cobro: calculado en un borrador, congelado en los demás, `0` en uno de hito o de soporte |
| `balance` | `received − applied` | `received − applied − appliedHere`: lo que queda **después** de este cobro. En uno anulado, `received − applied` |

- Así la pantalla dibuja recibido, ya descontado, descontado aquí y saldo sin restar, y las cuatro cifras siempre cuadran. En un borrador, `balance` es lo que quedará al confirmarlo; `GET …/billing` todavía no lo cuenta.
- `advance` es `null` en `Fixed`, en un proyecto en blanco y en un `Executed` cuya cotización no tiene hito de anticipo. Con hito y sin pago es un objeto en ceros: hay anticipo, pero no hay qué descontar.
- `charge.base`, `taxableBase`, `exemptBase`, `taxAmount` y `total`, y `taxes[]`, son **después** del descuento.
- Las respuestas que ya comparten esos cuerpos traen `advance`: crear borrador, `PUT …/lines`, `POST …/confirm`, `DELETE` del borrador y `PUT …/billing/settings`.

#### Desviaciones del contrato

- **D-1. Código de error nuevo:** 422 `projects.charge.advance_applied` en `DELETE …/payment` (§2.8). El contrato no lo nombra y ningún código existente lo dice.
- **D-2.** `appliedHere` es `null` en `GET …/billing`; el contrato no dice qué vale donde no hay un cobro.
- **D-3.** `applied` del detalle excluye el propio cobro, para que `received = applied + appliedHere + balance`; el contrato no lo define.

### 2.11 Efecto en las demás cifras

- **`totals`:** no cambia el código. `charged` y `paid` suman `Base`, que ya viene descontada: anticipo 4.000.000 más corte 1.760.000 son 5.760.000, lo trabajado. No se cuenta dos veces. `pending` sigue siendo lo que nadie ha tocado del plan.
- **Informe de ventas (666):** suma la base y el IVA congelados de cada cobro. El anticipo entra con su factura y el corte con lo que queda. No cambia; un corte en 0 facturado es una fila en 0.
- **Facturación (675):** nada crea todavía la factura de un cobro. Quien la cree toma los montos del cobro y no la suma de sus líneas; queda escrito en `.claude/rules/projects.md`.
- **Horas sin cobrar (648):** valora trabajo, no cambia.

### 2.12 Migración `AddProjectChargeAdvance`

Aditiva, en `projects.project_charges`: `advance_applied numeric(18,2) NOT NULL DEFAULT 0` y `advance_charge_id uuid NULL`, referencia blanda sin llave foránea, como `milestone_id`. El `Up` no borra, no altera y no corre SQL: las filas existentes quedan con `0` y `NULL`, y sus montos no se tocan. El valor por defecto cubre también al pod viejo, que inserta sin nombrar la columna.

Durante el despliegue, un pod viejo muestra el borrador sin descuento, lo confirma sin descontar (el saldo queda para el siguiente cobro) y deja quitar el pago de un anticipo en uso. Si eso último pasa, `Available` se queda en 0 y volver a registrar el pago lo corrige.

### 2.13 Decisiones tomadas

Decisión tomada: el descuento se calcula y se guarda al centavo también en COP, y las cifras del CA-3 son su vista en pesos; alternativa: redondear al peso en COP; se deshace con: un redondeo por moneda en `ChargeDraftCalculator`.
Decisión tomada: el reparto es por tipo de servicio y los centavos que sobran van a la mayor fracción, con empate a lo exento; alternativa: repartir por tasa y dejar el residuo en la última; se deshace con: cambiar la agrupación en `TaxesOf`.
Decisión tomada: un anticipo sin pagar viaja como objeto en ceros y no como `null`; alternativa: `null` hasta que se pague; se deshace con: devolver `null` en `FundsOf` cuando no hay pago.
Decisión tomada: un cobro cubierto del todo por el anticipo se confirma en 0 y sigue el ciclo normal; alternativa: marcarlo pagado al confirmar; se deshace con: una condición en `ProjectCharge.Confirm`.
Decisión tomada: las fases y las líneas muestran el trabajo sin descontar; alternativa: descontar también por fase; se deshace con: repartir `AdvanceApplied` en `PhasesOf`.
Decisión tomada: un cobro anulado conserva lo que descontó como historial; alternativa: ponerlo en 0 al anular; se deshace con: limpiarlo en `ProjectCharge.Void`.
Decisión tomada: el borrador no reserva saldo en `GET …/billing`; alternativa: restar también el borrador abierto; se deshace con: sumar su descuento calculado en `ProjectBillingComposer`.
Decisión tomada: confirmar congela el saldo de ese instante sin avisar si cambió desde que se leyó, como ya hace con las tarifas; alternativa: que el pago del anticipo suba la versión del borrador; se deshace con: tocar el borrador al pagar.

No son reversibles con un solo commit: el código nuevo de D-1 y las dos columnas. Se deciden aquí por la regla del 2026-12-06 de `CLAUDE.md` y se nombran para «Code Review».

### 2.14 Alternativas descartadas

- **Camino corto: restar el anticipo del total en el DTO.** El IVA quedaría sobre la base completa y lo confirmado se movería con cada pago.
- **Camino corto: copiar `Distribute` a Projects.** Dos copias de una regla de centavos que se separan solas.
- **Camino corto: redondear cada parte por separado.** Puede no sumar el descuento.
- **Una línea negativa «Anticipo» en `lines[]`.** No es una hora, rompe `billed` por historia y la llave de `project_charge_lines`.
- **Guardar el saldo en `project_billing_settings`.** Se desincroniza con cada pago o anulación, y su `version` es el `If-Match` del equipo.
- **Dejar quitar el pago y mostrar saldo negativo.** Los cobros vigentes descontarían dinero no recibido.
- **Tomar el candado del consecutivo al confirmar.** Gasta un número sin que nazca un cobro y hace esperar a toda la empresa.
- **No guardar `advance_charge_id` y deducirlo del plan.** Quitar un pago y armar las acciones tendrían que leer el plan de la cotización en cada escritura de cualquier cobro.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| --- | --- |
| `CentDistribution` | El cuerpo y las pruebas de `src/Modules/Quotations/Modules.Quotations.Domain/ProjectPricingMath.cs`; la ubicación, `src/BuildingBlocks/BuildingBlocks.Domain/Pricing/VatIncludedLine.cs` |
| Prueba de una pieza compartida de BuildingBlocks | `tests/Bootstrapper/Bootstrapper.UnitTests/WriteRacesTests.cs` |
| `FundsOf` e `IsInUse` | `ProjectAdvance.IsPending` en `P.Domain/ProjectAdvance.cs` |
| `HoldAsAdvance` | `Project.HoldTimeEntry` en `P.Domain/Project.cs` |
| `RemovePayment(advanceInUse, …)` | `Project.MoveStory(…, advancePending, …)` en `P.Domain/Project.cs` |
| El anticipo con seguimiento y versión esperada | `ProjectChargeWriter.FindExpectedAsync` en `P.Application/ProjectCharges.cs` |
| Acción que depende de los demás cobros | `IsLatestOfItsOwn` en `P.Application/ProjectChargeComposer.cs` |
| `ProjectAdvanceDto` | `ProjectBillingCompanyDto` en `P.Application/ProjectBillingDtos.cs` |
| Columna `NOT NULL` con valor por defecto | `excluded_entry_ids` en `P.Infrastructure/Persistence/ProjectsDbContext.cs` |
| Migración y su prueba | `20261223101556_AddProjectChargeConfirmation.cs` y `T.IntegrationTests/ProjectChargeConfirmationPersistenceTests.cs` (`TheMigrationKeepsExistingChargesAndHours`) |
| Carrera entre dos scopes | `AnEditInFlightLosesAgainstAChargeWrite` en el mismo archivo de pruebas |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el `Up` no borra ni pisa datos; TDD con evidencia; no inventar; BFF con el motivo escrito en el DTO; auditoría en la misma transacción, sólo con nombres de campos; editar los `.cs` con la herramienta de edición.
- `.claude/rules/projects.md`: el borrador no guarda montos; confirmar congela; quien cobra sube la `Version`; el anticipo se calcula al leer y se identifica por proyecto **e** hito; las `Can…` deciden y el composer nombra; el dinero no llega al tablero.
- `.claude/rules/sql-entre-modulos.md`: `OrdersReportSource` lee `base` y `tax_amount` de `project_charges`. No se renombra nada.
- `.claude/rules/quotations-pos-catalog.md`: nombra `ProjectPricingMath.Distribute`; se corrige la referencia.
- `.claude/rules/build-y-despliegue.md`: migración expand/contract, generada con el factory de diseño.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre.
- `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs`: Projects no referencia Quotations. No se modifica.

## 5. Archivos

**BuildingBlocks y Quotations**

- `src/BuildingBlocks/BuildingBlocks.Domain/Pricing/CentDistribution.cs` (nuevo): `Distribute`, movido.
- `src/Modules/Quotations/Modules.Quotations.Domain/ProjectPricingMath.cs`: sale `Distribute`.
- `src/Modules/Quotations/Modules.Quotations.Domain/ProjectMilestoneAllocation.cs` y `ProjectPlanPricer.cs`: llaman al compartido.

**`P.Domain`**

- `ProjectAdvance.cs`: `ProjectAdvanceFunds`, `FundsOf`, `IsInUse`.
- `ProjectChargeDraft.cs`: el descuento, `AdvanceApplied` y el IVA de lo que queda.
- `ProjectCharge.cs`: las dos propiedades, `Confirm`, `HoldAsAdvance`, `RemovePayment`.
- `ProjectsErrorCodes.cs`: `projects.charge.advance_applied`.

**`P.Application`**

- `ProjectBillingDtos.cs`: `ProjectAdvanceDto`, `Advance` en los dos cuerpos y los comentarios de montos y totales.
- `ProjectChargeDraftReader.cs`: lee los fondos; `ProjectChargeDraftView` suma `ProjectAdvanceFunds? Advance`.
- `ProjectChargeDrafts.cs`: `advance` en el detalle y `TaxesOf` con lo congelado.
- `ProjectBilling.cs`: `advance` en el plan.
- `ProjectChargeDraftWrites.cs`: sostener el anticipo; `advanceApplied` y `advanceChargeId` en los campos auditados.
- `ProjectCharges.cs`: `RemovePaymentAsync` mira si el anticipo está en uso.
- `ProjectChargeInvoicePayment.cs`: el comentario del orden de errores de quitar el pago.
- `ProjectChargeComposer.cs`: `RemovePayment` sólo si no está en uso.

**`P.Infrastructure/Persistence`**

- `ProjectsDbContext.cs`: las dos columnas.
- `Migrations/<fecha>_AddProjectChargeAdvance.cs` (nuevo, con Designer) y `ProjectsDbContextModelSnapshot.cs`.

**Pruebas**

- `tests/Bootstrapper/Bootstrapper.UnitTests/CentDistributionTests.cs` (nuevo): los casos de `Distribute`, movidos con sus literales desde `tests/Modules/Quotations/Modules.Quotations.UnitTests/ProjectPricingMathTests.cs`.
- `T.UnitTests/ChargeDraftCalculatorTests.cs`, `ProjectAdvanceTests.cs`, `ProjectChargeConfirmationTests.cs`, `ProjectChargeInvoicePaymentTests.cs`, `ProjectBillingHandlerTests.cs`, `ProjectChargeDraftWritesHandlerTests.cs`, `ProjectChargeInvoicePaymentHandlerTests.cs`: casos nuevos.
- `T.UnitTests/ProjectAdvanceHandlerTests.cs` y `T.IntegrationTests/ProjectChargePersistenceTests.cs`: sólo la firma de `RemovePayment`.
- `T.IntegrationTests/ProjectChargeConfirmationPersistenceTests.cs` y `CompanyReferenceLockApiTests.cs`: sólo las firmas de `ProjectChargeDraft` y `Confirm`.
- `T.IntegrationTests/ProjectAdvanceDiscountApiTests.cs` y `ProjectAdvanceDiscountPersistenceTests.cs` (nuevos).
- `T.IntegrationTests/ProjectsMigrationTests.cs` y `ProjectsBillingCutWorkerTests.cs`: un caso cada uno.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`: las líneas citadas de `ProjectCharges.cs` (272 y 448), sólo si se corren.

**Documentos**

- `README.md`: `advance`, el descuento, el código nuevo y la migración, en las secciones del plan, del borrador y del pago de Proyectos.
- `.claude/rules/projects.md`: la regla del descuento. `.claude/rules/quotations-pos-catalog.md`: el nombre nuevo de `Distribute`.

## 6. Pasos

Cada paso es un commit y empieza por la prueba en rojo. Si el rojo es de compilación, basta la salida del build. Las cifras son literales hechos a mano.

### Bloque 1 — El cálculo y lo que se guarda

**Paso 1. El reparto compartido (CA-2).** Prueba: `CentDistributionTests`, con los casos movidos y uno nuevo.

- `FourMillionOverATwelfthGivesTheCentToTheLargestFraction`: `Distribute(4_000_000m, [480_000m, 5_280_000m])` → `[333_333.33m, 3_666_666.67m]`.
- Cambio: mover el método y actualizar sus tres llamadas. Las pruebas de precio e hitos de Quotations siguen en verde sin tocar sus valores.

**Paso 2. El descuento en el cálculo (CA-1, CA-2, CA-3).** Prueba: `ChargeDraftCalculatorTests`. Las pruebas de hoy pasan `0m` y conservan sus valores.

- `TheExampleOfTheScreenIsExactToTheCent`: tarifa 120.000; 240 min al 19 % (480.000) y 2.640 min exentos (5.280.000); disponible 4.000.000. `AdvanceApplied` 4.000.000; `Amounts` = base 1.760.000,00, gravada 146.666,67, exenta 1.613.333,33, IVA 27.866,67; total 1.787.866,67. Los mismos, a pesos enteros: 146.667, 1.613.333, 1.760.000, 27.867 y 1.787.867; y lo que bajó cada base, 333.333 y 3.666.667.
- `SeveralRatesShareTheAdvanceAndTheTiedCentGoesToTheExemptBase`: 60 min a 95.000 en tipos de 19 %, 5 % y 0 %; disponible 100.000. Bases que quedan 61.666,67, 61.666,67 y 61.666,66; IVA 11.716,67 y 3.083,33; gravada 123.333,34; base 185.000,00; total 199.800,00.
- `AnAdvanceLargerThanTheHoursLeavesTheChargeInZero`: 90 y 20 min al 19 % (174.166,67); disponible 500.000. `AdvanceApplied` 174.166,67, los cuatro montos en 0 y una fila `(19, 0, 0)` en `Taxes`.
- `OnlyTheIncludedLinesAreDiscounted`: 90 min incluidos y 20 desmarcados; disponible 500.000 → `AdvanceApplied` 142.500,00.
- `TheAdvanceDoesNotTouchLinesNorPhases`: 90 min de una fase; disponible 100.000 → línea y `ThisCharge` 142.500,00, base 42.500,00, IVA 8.075,00.

**Paso 3. Fondos y agregado (CA-1, CA-4, CA-5).** Pruebas:

- `ProjectAdvanceTests.OnlyAPaidAdvanceIsReceived`: el cobro del hito en `Confirmed` e `Invoiced` → recibido 0, fecha `null`, `ChargeId` nulo; `Paid` el 2026-12-21 con base 4.000.000 e IVA 760.000 → recibido 4.000.000 (sin IVA) y esa fecha.
- `ProjectAdvanceTests.OnlyLiveChargesUseTheAdvance`: recibido 4.000.000; cobros con 1.000.000 (`Confirmed`), 500.000 (`Invoiced`), 250.000 (`Paid`) y 700.000 (`Voided`) → aplicado 1.750.000, disponible 2.250.000; sin contar el primero, aplicado 750.000.
- `ProjectAdvanceTests.AFixedProjectOrOneWithoutAnAdvanceHasNoFunds`: `null` en los dos.
- `ProjectAdvanceTests.AnAdvanceIsInUseWhileALiveChargeDiscountsIt`: `true` con uno vigente, `false` después de anularlo.
- `ProjectChargeConfirmationTests.ConfirmingFreezesTheAdvance`: 90 min, disponible 100.000 → `AdvanceApplied` 100.000, base 42.500, IVA 8.075, `AdvanceChargeId` el dado; al anular, `AdvanceApplied` sigue en 100.000. Con 0 disponible, `AdvanceChargeId` es `null`.
- `ProjectChargeInvoicePaymentTests.ThePaymentOfAnAdvanceInUseIsNotRemoved`: `projects.charge.advance_applied`, estado, fecha y versión intactos; uno facturado sin pago sigue en `false` y uno confirmado, en `not_invoiced`, aunque `advanceInUse` sea `true`.
- `ProjectChargeInvoicePaymentTests.HoldingAPaidAdvanceRaisesItsVersion`: sube uno; sobre uno facturado lanza `InvalidOperationException`.

**Paso 4. Migración y persistencia.** Pruebas:

- `ProjectsMigrationTests.TheChargeAdvanceUpOnlyAddsTwoColumns`: exactamente dos `AddColumnOperation` en `project_charges`: `advance_applied`, no nula y con valor por defecto, y `advance_charge_id`, nula.
- `ProjectAdvanceDiscountPersistenceTests.TheMigrationKeepsTheAmountsOfExistingCharges`: con el esquema en `20261223162043_AddPreviousCutBeforeChange`, un cobro `Executed` confirmado en 120.000 más 22.800 y un borrador; tras migrar quedan los mismos montos y versiones, 0 descontado y `advance_charge_id` nulo.
- `ProjectAdvanceDiscountPersistenceTests.TheDiscountSurvivesTheRoundTrip`: 333.333,33 y su `AdvanceChargeId`.

### Bloque 2 — Las rutas

La integración usa `OpenQuotedAsync` (anticipo de 2.000.000 más 380.000 de IVA, COP). El anticipo se marca, factura y paga por sus rutas, con fecha 2026-12-21. «Las horas grandes» son de Lina a 80.000: 360 min en «Talleres con el cliente» (480.000 al 19 %) y 3.960 min en «Mapa de procesos» (5.280.000 exentos).

**Paso 5. `advance` en las dos lecturas (CA-1, CA-2, CA-4).** Pruebas:

- `ProjectBillingHandlerTests.TheBillingPlanShowsItsAdvance`: `Executed` sin pagar → `(0, null, 0, null, 0)`; pagado → `(2.000.000, 2026-12-21, 0, null, 2.000.000)`. `Fixed` con el anticipo pagado, en blanco y `Executed` sin hito → `null`.
- `ProjectAdvanceDiscountApiTests.OnlyAPaidAdvanceIsDiscounted`: el mismo borrador de las horas grandes, con el anticipo facturado: `appliedHere` 0 y total 5.851.200; pagado: `appliedHere` 2.000.000, `applied` 0, `balance` 0, gravada 313.333,33, exenta 3.446.666,67, base 3.760.000, IVA 59.533,33 y total 3.819.533,33. `phases[].thisCharge` suma 5.760.000, y el cobro en la lista de `GET …/billing` trae los mismos montos.
- `ProjectAdvanceDiscountApiTests.UnmarkingHoursGivesTheAdvanceBack`: desmarcadas las exentas, `appliedHere` 480.000, `balance` 1.520.000 y total 0.

**Paso 6. Confirmar y la carrera (CA-1, CA-4).** Pruebas:

- `ProjectChargeDraftWritesHandlerTests.ConfirmingWithADiscountRaisesTheVersionOfTheAdvance`, y `ConfirmingWithoutADiscountLeavesTheAdvanceAlone` (saldo agotado).
- `ProjectAdvanceDiscountApiTests.TheAdvanceRunsOutAcrossCharges`: con `LogThreeAsync` (254.166,67) se confirma un cobro en 0, con `appliedHere` 254.166,67 y `balance` 1.745.833,33; se factura y se paga. Después, 3.960 min de Lina exentos: el borrador trae `applied` 254.166,67, `appliedHere` 1.745.833,33, `balance` 0 y base 3.534.166,67. Confirmado, un tercero de 60 min trae `appliedHere` 0 y base 80.000.
- `ProjectAdvanceDiscountApiTests.TheTotalsCountTheAdvanceOnce`: confirmado el cobro de las horas grandes, `totals.charged` 5.760.000, `totals.paid` 2.000.000, y `advance` del plan `(2.000.000, 2026-12-21, 2.000.000, null, 0)`. El detalle confirmado conserva `taxes[]` 313.333,33 e IVA 59.533,33.
- `ProjectAdvanceDiscountApiTests.AnAdvancePaidAfterConfirmingGoesToTheNextCharge`: el confirmado no se mueve y el siguiente borrador descuenta.
- `ProjectAdvanceDiscountPersistenceTests.RemovingThePaymentAndConfirmingDoNotBothWin`, en los dos órdenes con dos scopes: el segundo guardado da `RequestConcurrencyException`.

**Paso 7. Anular y quitar el pago (CA-4, CA-5).** Pruebas:

- `ProjectAdvanceDiscountApiTests.VoidingACutGivesItsAdvanceBack`: anulado el cobro de las horas grandes, el plan dice `applied` 0 y `balance` 2.000.000; el anulado conserva base 3.760.000 y `appliedHere` 2.000.000, con `balance` 2.000.000; un borrador nuevo vuelve a descontar 2.000.000.
- `ProjectAdvanceDiscountApiTests.ThePaymentOfADiscountedAdvanceIsNotRemoved`: 422 `projects.charge.advance_applied`, el pago sigue y sus acciones son `["EditPayment"]`; corregir la nota da 200. Anulado el cobro, las acciones son `["EditPayment", "RemovePayment"]`, quitar el pago da 200 y el borrador siguiente trae `received` 0 y `appliedHere` 0.
- `ProjectChargeInvoicePaymentHandlerTests.ARejectedRemovalIsNotAudited`.

### Bloque 3 — El corte y los documentos

**Paso 8. El corte mensual.** Prueba: `ProjectsBillingCutWorkerTests.TheCutDraftDiscountsThePaidAdvance`: el proyecto cotizado con el anticipo pagado y 60 min exentos de Lina el 2027-02-10; tras la corrida de la medianoche del 2027-03-01, el borrador (`createdByName` nulo) trae `appliedHere` 80.000, `balance` 1.920.000 y total 0. Es una prueba de caracterización: nace en verde porque el corte usa el mismo camino. Su rojo se demuestra pasando `0m` como disponible en `ProjectChargeDraftReader`, y se revierte.

**Paso 9. Documentos.** `README.md` y las dos reglas. Se comprueba con `ProjectsLayerTests`, `MultiReplicaInventoryTests` y `.\scripts\test-feature.ps1 -DryRun`; el gate lo corre la sesión que cierra la rama.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 2, 3, 5, 6 |
| CA-2 | 1, 2, 5 |
| CA-3 | 2 |
| CA-4 | 3, 5, 6, 7 |
| CA-5 | 3, 7 |

## 7. Atajos prohibidos

- Copiar `Distribute` en Projects, o referenciar Quotations desde Projects.
- Restar el anticipo en el DTO, en el composer o en un handler: el cálculo vive en `ChargeDraftCalculator`.
- Calcular el IVA sobre la base sin descontar, o restarle una proporción al IVA ya calculado.
- Guardar el saldo, o los montos o el descuento de un borrador.
- Confirmar con descuento sin subir la `Version` del anticipo, o subirla por SQL o `ExecuteUpdate`.
- Leer el pago y lo aplicado en dos consultas distintas.
- Dejar 0 por defecto en `advanceAvailable`, `advanceApplied` o `advanceInUse` para no tocar las llamadas existentes.
- Decidir `RemovePayment` sólo en el composer, o sólo en el handler.
- Rellenar en la migración los cobros ya confirmados, o recalcularlos.
- Escribir en las pruebas el esperado con la misma fórmula del código, o relajar el CA-3 con una tolerancia.
- Probar la carrera con dobles: va contra Postgres.

Ningún atajo está aprobado en la tarjeta.

## 8. Lo que queda al criterio del implementador

- Los nombres de variables y los ayudantes privados, y cómo se arma `ProjectAdvanceDto` desde los fondos, mientras la resta esté en un solo sitio.
- Los ayudantes de siembra (pagar el anticipo, registrar las horas grandes) y si se parten los minutos en varios registros.
- El texto en inglés del mensaje de `projects.charge.advance_applied`, en el estilo de los vecinos.
- El orden de las propiedades nuevas en los DTO, mientras los nombres sean los del contrato.

Risk: medio. Es dinero congelado y cambia la firma de `Confirm`, `Compute` y `RemovePayment`, que usan los hitos: sus pruebas siguen en verde con los mismos valores. Después del primer cobro confirmado con descuento, un `Down` borraría lo descontado; no se vuelve atrás sin respaldar esas dos columnas.
