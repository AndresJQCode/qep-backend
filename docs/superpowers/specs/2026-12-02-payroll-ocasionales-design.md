# Nómina: ingresos ocasionales y marca «Ya pagado»

Fecha: 2026-12-02. Estado: **aprobado por el owner** el 2026-12-02, con el comentario «aprobado» en la tarjeta: cubre el
contrato HTTP de este spec y D-1 a D-5 tal como se recomiendan.
Tarjeta: <https://trello.com/c/aMuVTujS>. Habilita <https://trello.com/c/4r5R9XTj> y <https://trello.com/c/912zFsvs>.
Verificado sobre `develop` `ff7faa10e`; el frontend, sobre su `develop` (`e70c0e2f`).

## Pedido y decisiones del owner (literal)

> «a-3 como lo tiene aleluya ya llevan tiempo trabajando con esto y saben lo que hacen»

> «a-4 como aleluya saben por que está ahí y a futuro creamos el archivo para bancos»

La tarjeta describe así la pantalla de Aleluya:

> - Ocasional: pago ocasional o por mera liberalidad (art. 128 CST). Sin importar el monto, no es ingreso salarial ni afecta la base
>   de seguridad social.
> - No constitutivo (el de hoy): si excede el 40 %, el exceso hace base sólo en seguridad social.
> - «Ya pagado»: se descuenta del archivo de banco; la colilla y las prestaciones no cambian.

De <https://trello.com/c/912zFsvs>, que se apoya en éste: «a-7 poner en semilla como lo hace aleluya los ofrece todo de una vez sin
que tengas que crearlos» y «dejarlos fuera» (los 10 conceptos excluidos).

## La tarjeta contra el código

Rutas bajo `src/Modules/Payroll/`: `D/` = `Modules.Payroll.Domain`, `A/` = `Modules.Payroll.Application`,
`I/` = `Modules.Payroll.Infrastructure`.

| La tarjeta dice | El código |
|---|---|
| Sólo hay constitutivo sí/no | Cierto: `A/InputsRequests.cs:8`, `D/Engine/EngineInput.cs:27` |
| `IncomeRule` suma todo lo no constitutivo e `IbcRule` aplica el 40 % | **Incompleto.** Los ingresos recurrentes no constitutivos también entran: `D/Engine/RecurringConceptRule.cs:77-84`, sumados en `D/Engine/PayrollEngine.cs:24` |
| El mes vive en `MonthAccumulators` y `MonthIncomeRule` | Cierto. **Falta:** ese acumulado es parte de `EngineInput` (`Prior`) y entra en la huella de la segunda quincena (`A/InputFingerprint.cs:25`) |
| Lo ocasional queda fuera de los parafiscales | **Ya es así para todo lo no salarial:** `ParafiscalBase` no lo suma (`D/Engine/IbcRule.cs:82`). Las provisiones tampoco (`D/Engine/ProvisionsRule.cs:29-30`). Ahí no cambia nada |
| Excel: columnas opcionales | El lector **exige todas** las de `Read` (`I/Excel/ClosedXmlInputsImporter.cs:55-62`): hay que separar obligatorias de opcionales |
| `alreadyPaid` no cambia la colilla | **No hay colilla ni PDF de nómina en el backend:** son no objetivos del spec base. Existen la liquidación en pantalla y el Excel «Resumen de nómina» (`A/Excel/PayrollColumnLayouts.cs:32`) |
| Ausentes = `false`, «así un frontend viejo no cambia nada» | **No se cumple si ya hay marcas.** El `PUT` reemplaza las listas y el frontend de hoy sólo reenvía concepto, valor y constitutivo (`toEmployeeInputsRequest`, `inputs-form.schema.ts`): guardar borraría las marcas. Ver D-2 |
| Lo aprobado o cerrado se lee de su foto | Cierto: `A/PeriodComposer.cs:114`. **Pero** la huella guardada se sigue comparando, en las quincenas que pagan vacaciones (`A/VacationPayments.cs:36-37`) y en las Aprobadas y Cerradas (`VacationLocks.WouldChangeAsync`): no puede cambiar sola |

## Lo legal

**Norma**

- **CST art. 128:** no son salario las sumas que el trabajador recibe ocasionalmente y por mera liberalidad, ni lo que recibe para
  cumplir sus funciones. Tampoco los auxilios habituales u ocasionales acordados, **cuando las partes lo dispusieron expresamente**.
- **Ley 1393/2010 art. 30:** para salud y pensión, los pagos laborales no salariales no pueden pasar del 40 % del total de la
  remuneración. No define «total de la remuneración» ni separa lo ocasional.

**Interpretación**

- **Consejo de Estado, Sección Cuarta, sentencia de unificación 25185 (2021-12-09):** el IBC se compone de lo que es salario por
  esencia, y el 40 % limita los pactos de desalarización. Sus reglas no dicen si lo ocasional entra en el total
  ([texto](<https://normograma.supersalud.gov.co/compilacion/docs/05001-23-33-000-2016-02496-01(25185)_20211209.htm>)).
- **UGPP, radicado 2024112000153911 (2024-01-24):** sí lo dice. El total es lo salarial, más lo no constitutivo pactado, más las
  licencias remuneradas; lo ocasional por mera liberalidad no se incluye. Su ejemplo saca el exceso con la misma cuenta de
  `IbcRule`. Es un criterio orientador, no obligatorio
  ([concepto](https://legalytributarioenlinea.co.pwc.com/Repositorio%20PwC/PDF/Doctrina/UGPP/OTROS-153911-24.pdf), que transcribe
  los dos artículos).

**Riesgo que la marca no quita:** que un pago sea ocasional depende de los hechos. Si es habitual o remunera el servicio, la UGPP
puede sumarlo a la base. QEP no lo valida: el rastro muestra cómo se clasificó cada línea y la auditoría, quién guardó la captura.

**Queda abierto:** el tratamiento fiscal de lo ocasional y si «devenguen» (umbral de exoneración, ET art. 114-1) lo incluye. Hoy el
motor mide ese umbral sólo con lo salarial y eso no cambia aquí.

## Semántica

Un ingreso capturado queda en uno de tres tipos:

| Tipo | `salaryConstitutive` | `occasional` |
|---|---|---|
| Constitutivo | `true` | `false` |
| No constitutivo | `false` | `false` |
| Ocasional | `false` | `true` |

| Base o total | No constitutivo (igual que hoy) | Ocasional |
|---|---|---|
| Total sobre el que se mide el 40 % | Entra | **No entra** (D-1) |
| Lo que se compara contra ese 40 % | Entra | **No entra** |
| IBC de salud, pensión y FSP; base de ARL | Sólo el exceso | Nada |
| Caja, ICBF, SENA | Nada | Nada |
| Prima, cesantías, intereses, vacaciones | Nada | Nada |
| Tope del auxilio, base de horas extras, exoneración | Nada | Nada |
| Total devengado, neto, costo empresa | Entra | Entra |
| Retención en la fuente | No existe el cálculo | No existe; la marca **no** significa «no gravado». Lo decide el proyecto 3 |

Las vacaciones leen el IBC del mes anterior (`A/VacationInputBuilder.cs:183-186`): si la marca bajó ese IBC, también baja su base.
Es consecuencia, no una regla nueva.

### Ejemplo

Salario de 5.000.000 al mes. Primera quincena: ingreso ocasional de 5.000.000. Segunda: no constitutivo de 4.000.000. ARL clase I,
SMMLV 1.750.905, mes completo. Sin auxilio de transporte: el salario pasa de 2 SMMLV.

| Del mes | Hoy (todo no constitutivo) | **D-1 recomendada** | Alternativa: ocasional sólo en el total |
|---|---:|---:|---:|
| Total para el 40 % | 14.000.000 | **9.000.000** | 14.000.000 |
| 40 % | 5.600.000 | **3.600.000** | 5.600.000 |
| No salarial comparado | 9.000.000 | **4.000.000** | 4.000.000 |
| Exceso | 3.400.000 | **400.000** | 0 |
| IBC y base de ARL | 8.400.000 | **5.400.000** | 5.000.000 |
| Salud y pensión del empleado (cada una) | 336.000 | **216.000** | 200.000 |
| FSP | 84.000 | **0** | 0 |
| ARL | 43.900 | **28.200** | 26.100 |
| Base de caja, ICBF y SENA | 5.000.000 | **5.000.000** | 5.000.000 |
| Total devengado | 14.000.000 | **14.000.000** | 14.000.000 |
| Neto | 13.244.000 | **13.568.000** | 13.600.000 |

Con la recomendada, la primera quincena cotiza sobre 2.500.000 (salud 100.000) y la segunda retiene la diferencia (116.000). Si el
único pago fuera el de 5.000.000, el IBC sería 6.000.000 como no constitutivo y 5.000.000 como ocasional: es el primer criterio de
aceptación.

## Motor

- `IncomeInput` suma `bool Occasional`, e `IncomeOutcome` suma `OccasionalIncome`, aparte de `NonSalaryIncome`.
- `MonthIncome` y `MonthAccumulators` suman `OccasionalIncome`. `IbcRule` no lo usa en ninguna cuenta, sólo en el rastro.
- `PayrollSummary.NonSalaryIncome` **sigue sumando** lo ocasional, porque se deriva de las líneas no constitutivas
  (`D/Engine/PayrollSummary.cs:45`): así cuadran devengado y neto. No es el mismo número que el acumulado del mes para el 40 %, y se
  deja escrito en los dos.
- `PayrollEngine.Version` pasa de `2026.11.5` a **`2026.12.1`** (R-26).

**Rastro.** Sólo cuando hay ocasional, para que lo demás quede idéntico:

- Línea del ingreso: dato «Pago ocasional» y nota «Ocasional o por mera liberalidad (CST art. 128): no suma al IBC ni al total del
  40 %. Depende de los hechos: si es habitual, la UGPP puede sumarlo».
- Línea `ibc`: dato «Pagos ocasionales del mes (fuera del IBC)», con el acumulado, y nota «Los pagos ocasionales no entran en el IBC
  ni en el total del 40 %».

**Huella** (`A/InputFingerprint.cs`). Se quita `occasional` de cada ingreso cuando es `false`, y `occasionalIncome` de `prior` cuando
es 0, igual que ya se hace con `vacations` vacía (líneas 28-33). Sin eso, el día del despliegue saldría un `sourceChanged` falso en
todo Liquidado con ingresos y en toda segunda quincena Liquidada, y no se podrían aprobar sin volver a liquidar. `alreadyPaid` **no
entra en `EngineInput`**: no puede cambiar ni una línea ni la huella.

## Contrato HTTP

Las rutas, los permisos, `If-Match` y los códigos existentes no cambian. Los 422 de campo son `validation.failed` con el mapa `errors`.

**Captura:** `PUT …/periods/{p}/employees/{e}/inputs`, sólo en `incomes[]`:

```json
{ "conceptId": "…", "amount": 5000000, "salaryConstitutive": false, "occasional": true, "alreadyPaid": false }
```

| Caso | Respuesta |
|---|---|
| Campo ausente o `null` | `false` (salvo D-2) |
| `occasional: true` con `salaryConstitutive: true` | 422 en `incomes[i].occasional`: «Un ingreso ocasional no constituye salario.» |
| `salaryConstitutive` ausente | 422 en `incomes[i].salaryConstitutive`, como hoy: `occasional` no lo reemplaza |
| `alreadyPaid: true` | Válido con los tres tipos |
| El empleado tiene marcas guardadas, `incomes` trae líneas y **ninguna** trae los campos nuevos (D-2) | 422 en `incomes`: «Hay ingresos marcados como ocasionales o ya pagados y esta pantalla no los conoce. Recarga la página.» |

La clave del último caso es `incomes`, sin índice, a propósito. La pantalla de hoy asigna una clave con índice a un campo que no
dibuja, y el mensaje se perdería; una sin índice cae en los errores sin campo (`inputsFieldPath` devuelve `null`,
`capture-sheet.tsx:234`). `incomes: []` sí pasa: es un borrado explícito.

**Respuesta:** `InputLineDto` suma al final `occasional: bool` y `alreadyPaid: bool`. Nunca son nulos; en horas y deducciones son
`false`. `defaultOccasional` es una sugerencia para la pantalla: en la captura manda lo que llega en el cuerpo.

**Concepto:** `POST` y `PUT …/concepts` aceptan `defaultOccasional: bool?`, y `PayrollConceptDto` lo devuelve como `bool`, al final.

| Caso | Respuesta |
|---|---|
| `POST` sin el campo | `false` |
| `defaultOccasional: true` en horas o deducción | 422 en `defaultOccasional`: «Sólo los ingresos pueden ser ocasionales.» |
| `defaultOccasional: true` y `defaultSalaryConstitutive` distinto de `false` | 422 en `defaultOccasional`: «Un ingreso ocasional no constituye salario.» |
| `PUT` sin el campo | Conserva el guardado si `defaultSalaryConstitutive` es `false`; si no, queda en `false` |

El `PUT` de concepto puede conservar porque hay una sola entidad con id. Las líneas de captura no traen id y no se pueden emparejar
con certeza. `defaultOccasional` entra en los nombres de campo auditados.

**Catálogo del sistema:** `SystemConcept` y `ResolvedConcept` suman `DefaultOccasional`, y los doce de hoy van en `false`. La tarjeta
912zFsvs agrega sus cuatro ocasionales con `DefaultSalaryConstitutive: false` y `DefaultOccasional: true`, sin cambiar más la forma.

**Recurrentes:** el contrato no cambia, y ninguno es ocasional ni «ya pagado». Ver D-5 para un concepto con `defaultOccasional`.

**Importación:** la fila de la vista previa (`InputsImportRowPreviewDto`) suma `occasional` y `alreadyPaid`, ambos `bool`.

## Excel de novedades

Columnas nuevas al final de la plantilla, **opcionales** al leer: `OCASIONAL` y `YA PAGADO`, con lista Sí / No. Una plantilla vieja
no da `header_mismatch`.

| Celdas, en un ingreso | Resultado |
|---|---|
| `OCASIONAL` = Sí, constitutivo vacío o No | Ocasional, no constitutivo (aunque el concepto sugiera otra cosa) |
| `OCASIONAL` = Sí, constitutivo = Sí | Error `payroll.import.row.occasional_constitutive`, campo `occasional` |
| `OCASIONAL` = No | No ocasional; el constitutivo, como hoy |
| `OCASIONAL` vacía o sin columna, constitutivo = Sí | No ocasional |
| `OCASIONAL` vacía o sin columna, constitutivo = No o vacío | La sugerencia `defaultOccasional` del concepto |
| `YA PAGADO` vacía o sin columna | `false` |

- Un valor distinto de Sí o No usa el `payroll.import.row.yes_no_invalid` de hoy, con el campo `occasional` o `alreadyPaid`.
- En horas o deducciones, cualquier valor en esas celdas es `payroll.import.row.occasional_not_allowed` (campo `occasional`) o
  `payroll.import.row.already_paid_not_allowed` (campo `alreadyPaid`).
- Importar reemplaza lo del empleado (R-24). Con plantilla vieja, **las marcas previas de los empleados del archivo se pierden**. No
  se bloquea: es un reemplazo explícito, con vista previa.

## Persistencia y migración

Migración `AddOccasionalAndAlreadyPaid` en `payroll`, **aditiva**:

- `period_inputs.occasional` y `period_inputs.already_paid`: `boolean NOT NULL DEFAULT false`.
- `concepts.default_occasional`: `boolean NOT NULL DEFAULT false`.
- Un `CHECK` en `period_inputs`: las dos marcas sólo en `Income`, y `occasional` sólo con `salary_constitutive IS FALSE`.
- En `concepts` no hay `CHECK`: un pod viejo puede cambiar `default_salary_constitutive` sin conocer la marca, y daría 500.
  Si deja una combinación inválida, el catálogo la lee como no ocasional.

Las filas viejas quedan en `false`. No hay migración de datos: un mes ya guardado en `jsonb` sin `occasionalIncome` se lee como 0. El
`Down` borra las columnas y con ellas las marcas.

## Quincenas, estados y versión

- **Acumulado:** la segunda quincena lee `NonSalaryIncome` y `OccasionalIncome` por separado.
- **Primera quincena liquidada con el motor viejo:** su ocasional del mes vale 0. Si un pago de ésa debía ser ocasional, se reabre
  (si está aprobada), se marca y se vuelve a liquidar; eso desactualiza la segunda, como hoy (R-14).
- **Aprobado o Cerrado:** no acepta capturas, tampoco «Ya pagado» (`PayrollPeriod.EnsureEditable`). Resultado, rastro y versión del
  motor salen de su foto. Si se reabre y se liquida, usa el motor nuevo con los mismos valores legales.
- **Liquidado:** la versión nueva del motor no lo desactualiza, porque no entra en la huella.
- **Guardar sólo «Ya pagado» en un Liquidado** lo deja desactualizado, como cualquier guardado
  (`PayrollPeriod.MarkOutdatedAfterEdit`). Volver a liquidar da las mismas cifras. Ver D-3.
- **`If-Match`:** sigue siendo la versión del período. Protege contra datos viejos (412), no contra un **bundle** viejo que recargó
  los datos: de ése se ocupa D-2.

## «Ya pagado» y los totales

No cambia `Net`, `TotalEarned`, `EmployerCost`, el aviso de neto negativo, el «Resumen de nómina» ni el rastro. No existe un total «a
pagar» distinto del neto: sólo «Neto», en la API, en el Excel y en la pantalla.

**Aviso operativo:** mientras no exista el archivo de banco, el «Neto» **incluye lo ya pagado**, y quien transfiera a mano con ese
número paga dos veces. La pantalla debe decirlo junto a la marca (tarjeta del frontend). El archivo futuro leerá `period_inputs`, que
queda fijo al aprobar, y puede unir cada marca con su línea por `income:{conceptId}:{posición}`.

## Rollout

- **Pod viejo con el esquema nuevo:** funciona. No nombra las columnas, inserta con el valor por defecto e ignora las claves nuevas
  del JSON.
- **Pod viejo que guarda o importa con marcas:** las pierde sin aviso, porque no tiene D-2. Por eso la pantalla nueva sale cuando ya
  no queda ningún pod viejo.
- **Pod viejo que liquida con marcas:** las trata como no constitutivas. Su huella difiere de la del pod nuevo, que responde
  `sourceChanged` e impide aprobar hasta volver a liquidar. Sin marcas, las huellas son iguales y no oscilan.
- **Volver atrás con marcas guardadas:** el código viejo liquida y aprueba sin ver la diferencia. No apruebes nómina en ese estado.

**Orden de despliegue:**

1. Backend de esta tarjeta, hasta que termine el rollout (hoy el manifiesto pide una réplica).
2. Pantalla de novedades (4r5R9XTj), con los tres tipos, «Ya pagado» y su aviso.
3. Catálogo de fábrica (912zFsvs).

El catálogo va de último porque la importación tomaría sus ocasionales por sugerencia y la pantalla vieja no los muestra. Entre 1 y 2
las marcas sólo entran por Excel o por la API; si alguien las usa, la pantalla vieja no puede guardar a ese empleado (D-2) y se
corrige por Excel.

## Qué no cambia

Constitutivos y no constitutivos, cálculo de recurrentes, horas, deducciones, provisiones, parafiscales, auxilio, exoneración,
redondeos, reglas de vacaciones, permisos, rutas, columnas del «Resumen de nómina» y los doce conceptos del sistema. No se construyen
el archivo de banco, la colilla, la retención en la fuente ni la detección de pagos habituales.

## Pruebas (RED antes que GREEN)

**Unitarias**

- `IbcRuleTests`: un ocasional que solo supera el 40 % no cambia IBC ni ARL, y el mismo valor no constitutivo sí; el ejemplo de este
  spec.
- Motor: segunda quincena con ocasional en la primera; devengado y neto lo incluyen; provisiones y parafiscales iguales; rastro con y
  sin ocasional; versión `2026.12.1`. Los casos de oro actuales pasan sin editar montos.
- `InputFingerprintTests`: huella **literal** calculada antes del cambio, para un ingreso sin marca y para una segunda quincena con
  `prior`; `occasional: true` sí la cambia.
- Validadores de captura y de concepto, el parser de Excel con cada fila de la tabla, y el catálogo con los doce en `false`.

**Integración**

- Captura: ida y vuelta de las marcas; cuerpo sin campos igual a hoy; D-2 con su clave y sin escribir; `incomes: []` pasa.
- `alreadyPaid` en `true` y en `false` dan líneas, resumen y huella idénticos.
- `PUT` de concepto sin el campo: conserva y apaga según la tabla.
- Importación con plantilla vieja y con plantilla nueva.
- Persistencia: un `INSERT` sin las columnas nuevas (pod viejo) y un mes guardado sin `occasionalIncome`.
- Un Aprobado liquidado antes se lee igual.

## Decisiones del owner

| | Pregunta | Recomendación | Alternativa |
|---|---|---|---|
| **D-1** | ¿Lo ocasional entra en el total del 40 %? La ley no lo dice y la pantalla de Aleluya tampoco | **No entra** ni en el total ni en lo comparado: coincide con la UGPP (2024) y es la más prudente de las dos | Sumarlo sólo al total: deja más no salarial sin cotizar, contra ese criterio |
| **D-2** | ¿Qué pasa si una pantalla vieja guarda sobre marcas existentes? | **Rechazar** con 422 y pedir recargar: el IBC nunca cambia en silencio | Ausente = `false` siempre, como dice la tarjeta: más simple, pero borra marcas sin avisar |
| **D-3** | ¿Cambiar sólo «Ya pagado» en un Liquidado obliga a liquidar otra vez? | **Sí**, como todo guardado de hoy | No desactualizar si lo único distinto es esa marca: menos pasos, más una comparación nueva en el dominio |
| **D-4** | ¿Subtotales propios de ocasional y de ya pagado en el período y en el Excel? | **No**: lo ocasional va en «Ingresos no salariales»; lo ya pagado se ve en la captura y llega con el archivo de banco | Agregarlos como informativos: ayuda a no pagar dos veces, y cambia `PayrollTotalsDto` y el Excel |
| **D-5** | ¿Se puede crear un recurrente con un concepto `defaultOccasional`? | **No**: 422 en `conceptId`, sólo al crear; los existentes se editan y siguen con la clasificación que tenían | Permitirlo y tratarlo como no constitutivo |

**Aviso para 912zFsvs, sin decidirlo aquí:** según la UGPP, lo que se entrega para trabajar (elementos de trabajo, gastos de
representación) tampoco entra en el total del 40 %, y esa tarjeta trae «Auxilio Elementos de Trabajo» como no constitutivo. Al revés,
las primas extralegales **pactadas** sí entran, y esa tarjeta marca «Primas extralegales» como ocasional. Conviene que el contador
revise la lista.

## Arquitectura, permisos y migración

- **Arquitectura:** sin módulos, referencias entre módulos ni servicios nuevos; no se toca `tests/ArchitectureTests/`. Sí cambia el
  contrato HTTP, y por eso pide aprobación.
- **Permisos:** ninguno nuevo. Capturar e importar siguen con los de lectura y gestión del período; los conceptos y recurrentes, con
  el de configuración.
- **Migración:** una, aditiva, compatible con pods viejos y sin migración de datos.

Risk: medio-alto. Cambia la base de seguridad social de quien use la marca, y un pago habitual marcado como ocasional es exposición
ante la UGPP. Sin marcas, los montos y las huellas quedan iguales. Los puntos delicados son la huella, la pantalla vieja y pagar dos
veces con el «Neto».

## Cierre de D-1 sin el contador (2026-12-13)

Decisión del owner: D-1 queda cerrada como se recomendó, sin consulta al contador. A la UGPP (2024) se suma la Sentencia de Unificación
del Consejo de Estado de 2021: el límite del 40 % no aplica a los pagos que la ley ya excluye del salario, como la bonificación
ocasional por mera liberalidad (CST art. 128). Detalle en [este spec](2026-12-13-payroll-work-accident-floor-design.md) § 3.
