# 724 — Proyectos: el descuento del anticipo por base gravada y exenta

- Tarjeta: 724, <https://trello.com/c/CxSvZiLi>. Completa el contrato de la 655 (`docs/superpowers/specs/2026-12-23-project-advance-discount-655-design.md`).
- Rama: `feature/project-advance-split-724`, desde `develop` `b8aac2fe9`. La 658 (prefactura) se construye sobre ella.

En las rutas de este documento, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

El cobro por horas descuenta el anticipo y reparte lo descontado entre la base gravada y la exenta, pero la respuesta sólo trae el total descontado y
las bases ya netas. La pantalla no puede mostrar cuánto se le descontó a cada base sin calcularlo, y eso es del servidor.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa 16 (CobroMes)
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna (el perfil no tiene arranque de punta a punta)

Criterios de aceptación (de la tarjeta; el número es para citarlos):

- (CA-1) Mesa 16: horas 480.000 gravadas al 19 % y 5.280.000 exentas, anticipo 4.000.000 → 333.333,33 de lo gravado y 3.666.666,67 de lo exento.
- (CA-2) Vale también en un cobro confirmado (cifras congeladas).
- (CA-3) `null` cuando `appliedHere` es `null`, y suma exacta: las dos partes dan `appliedHere`.

No cambian el cálculo del descuento, las bases netas, los impuestos, el total ni los demás campos. Sin códigos de error nuevos. Atajos aprobados por
el owner: ninguno.

Término: **Anticipo** (`Advance`), como en `docs/glosario.md`, que no se edita en la rama.

## 2. Diseño

### 2.1 Lo verificado en el código

- El contrato de hoy es el que dice la tarjeta: `ProjectAdvanceDto` (`P.Application/ProjectBillingDtos.cs`) lleva `Received`, `ReceivedOn`, `Applied`,
  `AppliedHere` y `Balance`; la ruta pide `projects.billing.manage`; `charge.taxableBase` y `charge.exemptBase` son netas.
- `GET …/billing` comparte ese DTO, con `AppliedHere` en `null` (`ProjectBillingComposer`).
- El detalle de un cobro sale siempre de un `ProjectChargeDraft`: el calculado (`ChargeDraftCalculator.Compute`) o el que `FrozenAsync` arma con lo
  congelado. Los de hito y soporte no tienen `ProjectChargeDraft` y no descuentan nada.
- `ProjectCharge.Confirm` congela en el mismo guardado las líneas **incluidas** (`project_charge_lines`, con `value numeric(18,2)` y
  `tax_percentage`), las bases netas y `advance_applied`. Las líneas no cambian después, tampoco al facturar, pagar o anular.

### 2.2 La división se deriva de lo congelado: sin columnas ni migración

Para cualquier cobro por horas, borrador o confirmado:

- `gravado descontado = Σ valor de las líneas incluidas con tasa > 0 − TaxableBase`
- `exento descontado = AdvanceApplied − gravado descontado`

Es **exacto, no aproximado**: `TaxableBase` se calculó como esa misma suma menos la parte repartida, todo son restas de cifras a dos decimales y no hay
redondeo. Como la segunda sale por diferencia, la suma es `appliedHere` por construcción. En el CA-1: 480.000 − 146.666,67 = 333.333,33, y
4.000.000 − 333.333,33 = 3.666.666,67.

Todos los datos están congelados, así que sirve para los cobros confirmados que ya existen: los que descontaron muestran su división y los anteriores a
la 655 (`advance_applied` en 0, bases sin descontar) dan 0 y 0. Si la empresa no cobra IVA, las líneas van con tasa 0 y todo es exento, igual que
`exemptBase`.

### 2.3 Piezas

| Pieza | Capa | Qué hace |
| --- | --- | --- |
| `ProjectAdvanceSplit(Taxable, Exempt)` | `P.Domain` | Record con lo descontado a cada base; `Total` es la suma y `None`, el de un cobro que no descuenta. |
| `ProjectChargeDraft.AdvanceSplit` | `P.Domain` | Propiedad calculada con §2.2. Un solo sitio para el borrador y lo congelado. |
| `ProjectAdvanceDto` | `P.Application` | Suma `AppliedHereTaxable` y `AppliedHereExempt`. `Of` recibe la división, no un total. |
| `ProjectChargeDetailComposer` y `ProjectBillingComposer` | `P.Application` | Pasan la división o `null`. No calculan. |

```csharp
// P.Domain/ProjectChargeDraft.cs
public sealed record ProjectAdvanceSplit(decimal Taxable, decimal Exempt)
{
    public static readonly ProjectAdvanceSplit None = new(0m, 0m);
    public decimal Total => Taxable + Exempt;
}
// en ProjectChargeDraft, sin tocar su constructor:
public ProjectAdvanceSplit AdvanceSplit { get; }  // calculada, no guardada

// P.Application/ProjectBillingDtos.cs
public sealed record ProjectAdvanceDto(decimal Received, DateOnly? ReceivedOn, decimal Applied, decimal? AppliedHere,
    decimal? AppliedHereTaxable, decimal? AppliedHereExempt, decimal Balance);
public static ProjectAdvanceDto? Of(ProjectAdvanceFunds? funds, ProjectAdvanceSplit? here, bool voided = false);
```

`Of` saca las tres cifras del mismo argumento (`here?.Total`, `here?.Taxable`, `here?.Exempt`): las tres son `null` a la vez o ninguna (CA-3).

En el detalle, la división se toma **después** de que el composer arma lo congelado: `draft?.AdvanceSplit ?? ProjectAdvanceSplit.None`, donde `draft` es
el calculado o el de `FrozenAsync`. `None` queda sólo para hito y soporte, cuyo `AdvanceApplied` siempre es 0: `Confirm` es lo único que lo escribe y
congela las fases a la vez.

### 2.4 Contrato

En `advance`, junto a `appliedHere`, antes de IVA y al centavo:

| Campo | `GET …/billing` | `GET …/charges/{chargeId}` |
| --- | --- | --- |
| `appliedHereTaxable` | `null` | Lo descontado de la base gravada, todas las tasas mayores que 0 juntas, como `taxableBase` |
| `appliedHereExempt` | `null` | Lo descontado de la base exenta |

En uno de hito o de soporte son 0 y 0, como su `appliedHere`. En uno anulado son lo que descontó, como historial. Es aditivo: quien no lea los campos
no se entera.

- **D-1.** La tarjeta sólo nombra `GET …/charges/{chargeId}`. Los campos salen en todas las respuestas que comparten el DTO: con cifras, crear
  borrador, `PUT …/lines` y `POST …/confirm`; en `null`, `GET …/billing`, `PUT …/billing/settings` y `DELETE` del borrador. Motivo: es el mismo objeto, y la
  pantalla repinta el cobro con la respuesta de cada escritura; dos formas de `advance` obligarían a releerlo.

### 2.5 Decisiones tomadas

Decisión tomada: la división se deriva al leer de las líneas y las bases congeladas, sin guardar nada; alternativa: dos columnas en `project_charges`; se deshace con: una migración aditiva que las llene al confirmar y un `AdvanceSplit` que las lea.
Decisión tomada: las tasas mayores que 0 van juntas en `appliedHereTaxable`, como en `taxableBase`; alternativa: lo descontado por tasa en `taxes[]`; se deshace con: sumar el descuento a `ChargeDraftTax`.

### 2.6 Alternativas descartadas

- **Camino corto: restar en el composer o en el DTO.** Es una regla del cobro y va en Domain, donde la usan el borrador y lo congelado (y la 658).
- **Camino corto: que la pantalla sume `lines[]` y reste.** Es justo lo que la tarjeta quita.
- **Dos columnas nuevas.** Repiten un dato que ya se deduce exacto, obligan a rellenar lo ya confirmado y chocan con la migración de la 658.
- **Volver a correr `CentDistribution.Distribute` sobre lo congelado.** Si el criterio de reparto cambia, un cobro viejo mostraría una división que no
  cuadra con sus bases guardadas.
- **Que `TaxesOf` devuelva también los descuentos.** Cambia el cálculo y su firma para un dato que ya sale de sus resultados, y en lo congelado es el
  mismo problema del punto anterior.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| --- | --- |
| `ProjectAdvanceSplit` con `Total` derivado | `ProjectChargeAmounts` en `P.Domain/ProjectCharge.cs` |
| Propiedad calculada sobre un record | `ProjectAdvanceFunds.Available` en `P.Domain/ProjectAdvance.cs` |
| Campos y fábrica del DTO | `ProjectAdvanceDto.Of` en `P.Application/ProjectBillingDtos.cs` |
| Prueba del cálculo con literales | `TheExampleOfTheScreenIsExactToTheCent` en `T.UnitTests/ChargeDraftCalculatorTests.cs` |
| Prueba de confirmar con descuento | `ConfirmingWithADiscountRaisesTheVersionOfTheAdvance` en `T.UnitTests/ProjectChargeDraftWritesHandlerTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con evidencia; BFF con el motivo escrito en el DTO; no inventar; editar los `.cs` con la herramienta de edición.
- `.claude/rules/projects.md`: el descuento se calcula en un solo sitio y ni el DTO, ni el composer, ni el handler lo recalculan; el saldo sólo se resta
  en `ProjectAdvanceDto.Of`; confirmar congela.
- `.claude/rules/pruebas-y-entorno-local.md`: integración filtrada por nombre de prueba, con Kiri en Windows.
- `.claude/rules/build-y-despliegue.md`: no aplica migración; si el modelo de EF cambia, algo se hizo mal.

## 5. Archivos

- `P.Domain/ProjectChargeDraft.cs`: `ProjectAdvanceSplit` y `ProjectChargeDraft.AdvanceSplit`.
- `P.Application/ProjectBillingDtos.cs`: los dos campos, `Of` y su comentario (qué son, cuándo son `null` y por qué viajan: la pantalla no los calcula).
- `P.Application/ProjectChargeDrafts.cs`: `ProjectChargeDetailComposer` pasa la división.
- `P.Application/ProjectBilling.cs`: sólo el nombre del argumento de `Of`, que sigue en `null`.
- `T.UnitTests/ChargeDraftCalculatorTests.cs`: la división del cálculo.
- `T.UnitTests/ProjectChargeDraftWritesHandlerTests.cs`: la división congelada y la de un cobro de hito.
- `T.UnitTests/ProjectBillingHandlerTests.cs`: `null` en el plan.
- `T.IntegrationTests/ProjectAdvanceDiscountApiTests.cs`: los campos por HTTP, desde Postgres.
- `README.md`, «Descuento del anticipo (tarjeta 655)»: dos filas en la tabla de `advance` y que se derivan de lo congelado.
- `.claude/rules/projects.md`: en la regla del descuento, que la división sale de `ProjectChargeDraft.AdvanceSplit` y no se guarda.

`docs/estado.md`, su registro y el glosario no se tocan.

## 6. Pasos

Un solo bloque, un implementador. Cada paso es un commit y empieza por la prueba en rojo; si el rojo es de compilación, basta la salida del build. Las
cifras son literales hechos a mano.

**Paso 1. La división en el cálculo (CA-1, CA-3).** Pruebas en `ChargeDraftCalculatorTests`, sobre `draft.AdvanceSplit`:

- `TheExampleOfTheScreenIsExactToTheCent` (se amplía): `(333_333.33m, 3_666_666.67m)` y `Total` 4.000.000.
- `SeveralRatesShareTheAdvanceAndTheTiedCentGoesToTheExemptBase` (se amplía): 100.000 en tercios → `(66_666.66m, 33_333.34m)`, con 19 % y 5 % juntas.
- `OnlyTheIncludedLinesAreDiscounted` (se amplía): `(142_500m, 0m)`; la hora desmarcada de 31.666,67 no cuenta.
- `WithoutVatTheWholeAdvanceComesFromTheExemptBase` (nueva): 90 min de un tipo al 19 %, `itemizesVat: false`, disponible 100.000 → `(0m, 100_000m)`.
- `WithoutAnAdvanceNothingIsSplit` (nueva): 90 min gravados y 60 exentos, disponible 0 → `(0m, 0m)`.

Cambio: `ProjectAdvanceSplit` y `AdvanceSplit`.

**Paso 2. El contrato (CA-2, CA-3).** Pruebas:

- `ProjectBillingHandlerTests.TheBillingPlanShowsItsAdvance` (se amplía): `(0, null, 0, null, null, null, 0)` sin pagar y
  `(2.000.000, 2026-12-21, 0, null, null, null, 2.000.000)` pagado.
- `ProjectChargeDraftWritesHandlerTests.AConfirmedChargeKeepsTheSplitOfItsAdvance` (nueva): 90 min gravados y el anticipo de 2.000.000 pagado. La
  respuesta de confirmar trae `appliedHere` 142.500, gravado 142.500 y exento 0; con la variante pasada luego a IVA 0 en el catálogo, releer el
  detalle da lo mismo.
- `ProjectChargeDraftWritesHandlerTests.AMilestoneChargeSplitsNothing` (nueva): el detalle del cobro del anticipo da `appliedHere` 0, 0 y 0.
- `ProjectAdvanceDiscountApiTests` (se amplían tres, con un ayudante `SplitOf(body)` aparte de `AdvanceOf`). Con las horas grandes y 2.000.000:
  - `OnlyAPaidAdvanceIsDiscounted`: borrador sin pago `(0, 0)`; con pago `(166.666,67, 1.833.333,33)`.
  - `TheTotalsCountTheAdvanceOnce`: el confirmado, releído, `(166.666,67, 1.833.333,33)`; en `GET …/billing`, las dos propiedades existen y son `null`.
  - `VoidingACutGivesItsAdvanceBack`: el anulado conserva `(166.666,67, 1.833.333,33)`.

Cambio: el DTO, `Of` y los dos composers. La integración corre sólo en GREEN, filtrada por esos tres nombres.

**Paso 3. Documentos.** README y `.claude/rules/projects.md`. Sin prueba: no hay comportamiento.

| Criterio | Prueba |
| --- | --- |
| CA-1 | `TheExampleOfTheScreenIsExactToTheCent`; por HTTP, `OnlyAPaidAdvanceIsDiscounted` con la misma proporción |
| CA-2 | `AConfirmedChargeKeepsTheSplitOfItsAdvance`, `TheTotalsCountTheAdvanceOnce`, `VoidingACutGivesItsAdvanceBack` |
| CA-3, `null` | `TheBillingPlanShowsItsAdvance`, `TheTotalsCountTheAdvanceOnce` |
| CA-3, suma | `TheExampleOfTheScreenIsExactToTheCent`, `SeveralRatesShareTheAdvanceAndTheTiedCentGoesToTheExemptBase` |

Las pruebas que hoy afirman bases, IVA, total, `appliedHere` y `balance` siguen en verde sin cambiar sus valores: es la evidencia de que nada más cambió.

## 7. Atajos prohibidos

- Restar bases en el composer, el DTO o el handler.
- Tocar `Compute`, `TaxesOf` o `CentDistribution`, o repartir otra vez para lo congelado.
- Agregar columnas o una migración.
- Leer tarifas, tasas o tipos de servicio de hoy para un cobro confirmado.
- Redondear las partes: las cifras ya vienen al centavo, y un redondeo escondería un descuadre.
- Calcular en la prueba el valor esperado con la misma resta (`480_000m - draft.Amounts.TaxableBase`): van literales.

## 8. Lo que queda al criterio del implementador

- Si `ProjectAdvanceSplit` vive en `ProjectChargeDraft.cs` o en `ProjectAdvance.cs`.
- Reordenar `ProjectChargeDetailComposer` para calcular `advance` después de armar lo congelado, sin sumar consultas.
- Los ayudantes de las pruebas y la redacción de los comentarios, el README y la regla.
