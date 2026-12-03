# Nómina: frecuencia de los conceptos recurrentes y nota por quincena

Fecha: 2026-12-03. Estado: **aprobado por el owner el 2026-12-03** («aprobado», D-1 a D-5 con las recomendaciones).
Tarjeta: <https://trello.com/c/YwKCLis0>. Independiente de la de ausencias (<https://trello.com/c/zhlQpwV5>).
Verificado sobre `develop` `c8bb2a813`; el frontend, sobre su `develop` `1d345247`.

## Pedido

La tarjeta la creó la sesión de frontend después del «Aprobado» del owner a su análisis del 2026-12-03
(`qep-frontend`, rama `feature/payroll-novedades-analisis`, `57ab7caf`,
`docs/superpowers/specs/2026-12-03-payroll-novedades-campos-analisis.md`, § 7.3, § 7.5 y § 9). Ese «Aprobado» no cubre este
contrato. La tarjeta 2 del análisis dice, literal:

> **Qué:** `frequency: 'EveryHalf' | 'FirstHalf' | 'SecondHalf'` en el recurrente (por defecto `EveryHalf`) y
> `notes: string | null` (≤ 500) en `PUT …/periods/{p}/employees/{e}/inputs`, devuelto en `inputs`. **Por qué:** el Excel
> paga «bono del 30» y «alquiler de cómputo los 30» sólo en la segunda quincena, y anota observaciones por empleado.

## La tarjeta contra el código

Rutas bajo `src/Modules/Payroll/`: `D/` = `Modules.Payroll.Domain`, `A/` = `Modules.Payroll.Application`,
`I/` = `Modules.Payroll.Infrastructure`. `QF/` = `qep-frontend/src/features/payroll/`.

| La tarjeta o el análisis dicen | El código |
|---|---|
| `RecurringConceptRule.cs:30-43` aplica cada recurrente en todas las quincenas | Cierto, pero **sólo recorre lo que le entregan**. Qué recurrente entra ya se decide antes, en `A/EngineInputFactory.cs:101-137`: ahí salen los inactivos, los agotados y los de concepto archivado. La frecuencia es el mismo tipo de decisión |
| Por defecto `EveryHalf`, para que un cliente viejo no cambie nada | **Cierto al crear, falso al editar.** El `PUT` del recurrente reemplaza todas las condiciones (`D/RecurringConcept.cs:74`, `A/SaveRecurringConcept.cs:160`) y la pantalla de hoy no manda `frequency` (`QF/types/recurring-form.schema.ts`, `toRecurringRequest`). Con ese defecto, cambiar el valor de un «bono del 30» lo volvería de todas las quincenas |
| «Así un backend viejo no cambia nada» (§ 7.3) | **Falso.** Un backend viejo ignora el campo y paga en las dos quincenas. Por eso el backend va primero |
| `payroll.recurring.frequency_invalid` (422) | **No existe ni hace falta.** El campo hermano, `mode`, es `string?` con `EnumNames.TryParse` en el validador (`A/PayrollInputsValidators.cs:136-137`) y responde 422 `validation.failed` con `errors` |
| La nota va en el `PUT` de capturas | El `PUT` reemplaza las tres listas (`D/PayrollPeriod.cs:106-112`, `306-316`) y **no hay fila por empleado** donde guardarla: `period_inputs` es una fila por línea y `employee_results` se reemplaza al liquidar (`I/Persistence/PayrollResultStore.cs:26-46`) |
| La nota no afecta el cálculo | Cierto si no entra en `EngineInput`. **Pero hoy cualquier guardado desactualiza un Liquidado** (`D/PayrollPeriod.cs:110`, `319-325`), aunque nada haya cambiado. Ver D-2 |
| «Decisión: ninguna abierta» | Hay cinco: D-1 a D-5 |

También verificado:

- **No hay otros períodos que los quincenales:** del 1 al 15 y del 16 al último día (`D/QuincenaCalendar.cs:6-15`).
  `TransportFrequency.Monthly` sólo mueve el auxilio a la segunda.
- **Los recurrentes no se importan ni tienen vista previa.** La plantilla de Excel es de capturas (`A/Import/InputsImportColumns.cs`)
  y las vistas previas son la de esa importación y la de vacaciones. Nada que cambiar.

## Frecuencia

`RecurringFrequency { EveryHalf, FirstHalf, SecondHalf }`, enum nuevo en `D/`. `EveryHalf` es el primer miembro a propósito: es el
valor por defecto del CLR y el de la columna.

### Dónde se filtra

En `EngineInputFactory.RecurringOf`, con `period.Half`: si la frecuencia no incluye esa quincena, el recurrente no entra en
`EngineInput.Recurring`. `RecurringInput`, `RecurringConceptRule` y el resto del motor **no cambian**. La regla queda como método del
dominio (`RecurringConcept.AppliesIn(PayrollHalf)`).

No se filtra en `RecurringConceptRule` porque la frecuencia tendría que viajar en `RecurringInput`: entraría en la huella, habría
que sacarla a mano cuando sea `EveryHalf` (como `occasional`, `A/InputFingerprint.cs:35-47`) y cambiar la frecuencia desactualizaría
también la quincena que no cambia de resultado.

### Efectos

| Tema | Resultado |
|---|---|
| **Valor** | `amount` es lo que se paga **cada vez**. Pasar de `EveryHalf` a `SecondHalf` no lo duplica: el total del mes baja a la mitad |
| **Tope, acumulado y saldo** | Salen de las líneas guardadas (`A/LiquidatePeriod.cs:121-127`, `I/…/PayrollResultStore.cs:48-73`). Una quincena que no aplica no deja línea y no consume tope. Un préstamo `SecondHalf` tarda el doble en agotarse. `accumulated`, `remaining` y `status` no cambian de significado: en la quincena que no paga sigue `Active` |
| **Fijo** | Completo en la quincena que aplica, sin importar los días, como hoy |
| **Proporcional** | `valor × días trabajados ÷ 15`, con los días **de la quincena que paga** y sin los de vacaciones, como hoy (`D/Engine/RecurringConceptRule.cs:22,37`). D-5 |
| **Ingresa el 20** | `SecondHalf`: el fijo paga completo; el proporcional, 11 ÷ 15 |
| **Se retira en la primera** | `SecondHalf` no se paga ni se descuenta. D-4 |
| **IBC y 40 %** | Se miden sobre el mes: la segunda suma `Prior` (`D/Engine/MonthIncomeRule.cs:25-27`, `D/Engine/IbcRule.cs:32-35`). El IBC del mes es el mismo en cualquier frecuencia si el total pagado es el mismo; cambia cuánto se retiene en cada quincena |
| **Vacaciones** | Leen el IBC del mes anterior completo (`A/VacationInputBuilder.cs:164-187`): no depende de la quincena |
| **Provisiones y aportes** | Iguales en el mes, salvo lo que muevan el auxilio y las horas (abajo) |
| **Auxilio de transporte** | Sólo con `SalaryAndSalaryIncome` e ingreso salarial: si `SecondHalf` hace pasar el tope en la segunda, lo pagado en la primera no se descuenta (CST 149, `TransportAllowanceRule.cs:48-54`); con `FirstHalf` no se paga en ninguna. Es la regla de hoy para un ingreso capturado |
| **Horas extras** | Sólo con `SalaryAndMonthSalaryIncome`: la base suma los ingresos salariales **hasta esa quincena** (`PayrollEngine.cs:27`). Un `SecondHalf` salarial no sube las horas de la primera, igual que uno capturado |
| **Neto negativo** | Una deducción `SecondHalf` se junta en una quincena. Si no alcanza, bloquea la aprobación como hoy (`negative_net`) |

**Ejemplo.** Salario 2.000.000, mes completo, recurrente fijo **no constitutivo**, SMMLV 1.750.905. Salud del empleado (la pensión es
igual):

| | `EveryHalf` de 800.000 | `SecondHalf` de 1.600.000 | `FirstHalf` de 1.600.000 |
|---|---:|---:|---:|
| IBC acumulado, primera | 1.080.000 | 1.000.000 | 1.560.000 |
| Salud, primera | 43.200 | 40.000 | 62.400 |
| IBC del mes | 2.160.000 | 2.160.000 | 2.160.000 |
| Salud, segunda | 43.200 | 46.400 | 24.000 |
| **Salud del mes** | **86.400** | **86.400** | **86.400** |

### Huellas, fotos y versión del motor

- **`EveryHalf` no cambia ninguna huella**, porque `EngineInput` queda idéntico en forma y contenido. No hay que tocar
  `InputFingerprint`. Cubre Liquidados, Aprobados, Cerrados y las quincenas que pagan vacaciones (`A/VacationPayments.cs:36-37`).
- **`PayrollEngine.Version` se queda en `2026.12.1`.** R-26 la sube cuando cambia una regla del motor, y con la misma entrada da la
  misma salida. Ocasionales sí la subió porque cambió `IbcRule`.
- **Aprobado o Cerrado** no recalcula. El bloqueo de vacaciones compara la huella con el cambio contra la de hoy sin él
  (`A/VacationLocks.cs:54-70`): una frecuencia editada está en las dos y no bloquea.

**Editar la frecuencia con períodos abiertos** se comporta como editar el valor hoy: no marca nada; el `sourceChanged` se calcula al
leer (`A/PeriodApprovals.cs:36-39`).

| Estado | Efecto |
|---|---|
| Borrador, Reabierto | Se usa al liquidar |
| Liquidado cuya quincena **gana o pierde** el recurrente | `sourceChanged`: no se aprueba hasta volver a liquidar. Si paga vacaciones, las siguientes responden `payroll.vacation.not_paid_yet` hasta entonces |
| Liquidado cuya quincena no gana ni pierde, o recurrente inactivo, agotado o archivado | Nada |
| Segunda Liquidada cuando se vuelve a liquidar la primera | Desactualizada (R-14) |

**No es retroactivo.** Con la primera ya aprobada, pasar de `EveryHalf` a `SecondHalf` paga también en la segunda de ese mes; pasar
de `SecondHalf` a `FirstHalf` deja ese mes sin pago. La pantalla nueva debe decir «rige para las quincenas que se liquiden desde
ahora».

## Nota por empleado y quincena

### Persistencia

Tabla nueva `payroll.period_notes`: una fila por período y empleado, dentro del agregado `PayrollPeriod`.

- Existe **sin capturas y sin liquidar**.
- Ni el reemplazo de capturas, ni la importación, ni un pod viejo la tocan.
- Nota vacía = la fila se borra. La fila no cuenta para `hasInputs`.

Se descartan una columna en `period_inputs` (se pierde con las líneas y no existe sin ellas) y una en `employee_results` (no existe
antes de liquidar).

### Reglas

- **Huella:** no entra en `EngineInput`, ni en `LiquidationPlanner`, ni en el resultado guardado. No puede cambiar una cifra.
- **Desactualizar (D-2, recomendada):** un Liquidado se desactualiza sólo si **las líneas** cambiaron. `ReplaceInputs` compara lo
  guardado del empleado con lo que llega, por tipo y en orden: concepto, horas, valor, constitutivo, `occasional` y `alreadyPaid`.
  Si son iguales, no reescribe las filas ni marca nada.
  - La versión **sí sube** (R-17), así que el `If-Match` de otra pantalla da 412.
  - `alreadyPaid` está en la comparación: D-3 del 2026-12-02 (marcar «ya pagado» desactualiza) sigue vigente.
  - Guardar sin cambiar nada deja de desactualizar. Es consecuencia, y el resultado sería el mismo.
  - La comparación no despeja un `outdated` anterior, y la importación no cambia: siempre desactualiza.
- **Estados:** la escritura sigue la regla de las capturas. Aprobado y Cerrado responden 422 `payroll.period.not_editable`; para
  corregir una nota se reabre. Se **lee** en todos los estados. Como no es editable, no necesita foto.
- **Excluido:** 422 `payroll.employee.not_liquidable`, como hoy. Si queda excluido después, `inputs` llega vacío con `notes: null` y
  la nota sigue guardada, igual que sus capturas.
- **Importación de Excel:** no la lee ni la borra. La plantilla es por concepto, con varias filas por empleado: no hay columna.
- **Liquidar, reabrir y aprobar** no la tocan. No se copia a la quincena siguiente.

### Datos personales y de salud

Es texto libre: puede traer diagnósticos o embargos (dato sensible, Ley 1581).

- La ve quien tiene `payroll.period.read`, sólo en el detalle del empleado. No viaja en la lista de empleados ni de períodos.
- `audit.entries` guarda el nombre `notes`, nunca el texto, y sólo si cambió. Tampoco va en `period_events`, en logs ni en mensajes
  de error.
- No sale en el «Resumen de nómina» (D-3).
- La pantalla debe advertir: «No escribas diagnósticos ni datos de salud».

## Contrato HTTP

Sin rutas, permisos ni códigos nuevos. Los errores de campo son 422 `validation.failed` con `errors`.

### Recurrentes

`POST` y `PUT …/payroll/companies/{c}/employees/{e}/recurring-concepts[/{id}]`, `frequency` opcional:

```json
{ "conceptId": "…", "mode": "Fixed", "amount": 126000, "salaryConstitutive": false, "cap": null, "frequency": "SecondHalf" }
```

| Caso | Respuesta |
|---|---|
| `POST` sin el campo, o `null` | `EveryHalf` |
| `PUT` sin el campo, o `null` | **Conserva el guardado**, como `defaultOccasional` en el `PUT` de concepto: hay una entidad con id |
| `""`, `"secondHalf"`, `"1"`, `"Monthly"` | 422 en `frequency`: «Elige una frecuencia válida (EveryHalf, FirstHalf o SecondHalf).» |
| Un valor JSON que no es texto (`1`, `{}`) | Cuerpo mal formado: lo mismo que hoy con `mode` |

El campo es `string?` en la solicitud, nunca el enum: así un valor desconocido llega al validador y no falla al leer el cuerpo. Vale
para ingresos y deducciones. `RecurringConceptDto` suma al final `frequency: string`, **nunca nulo**; viaja en la lista y en
`recurring[]` del detalle del empleado. En la auditoría, `frequency` va siempre al crear y sólo si cambió al editar. `PayrollLabels`
suma «Todas las quincenas», «Primera quincena» y «Segunda quincena».

### Capturas

`PUT …/payroll/periods/{p}/employees/{e}/inputs`, `notes` opcional junto a las tres listas:

```json
{ "overtime": [], "incomes": [], "deductions": [], "notes": "Horas extras hasta el 8 de noviembre" }
```

| `notes` | Resultado (D-1, recomendada) |
|---|---|
| Ausente o `null` | **Conserva** la nota guardada |
| `""` o sólo espacios | La borra |
| Texto | Se recorta en los extremos y se guarda; conserva saltos de línea |
| Más de 500 caracteres ya recortado | 422 en `notes`: «La nota no puede pasar de 500 caracteres.» |
| Contiene el carácter nulo (`\u0000`) | 422 en `notes`: «La nota tiene un carácter no permitido.» PostgreSQL no lo guarda y sería un 500 |

**Respuesta:** `EmployeeInputsDto` suma al final `notes: string | null`; `null` si no hay. Llega en el `GET` del empleado y en la
respuesta del `PUT`.

**Contra el precedente D-2 de ocasionales** (422 si una pantalla vieja borraría marcas): allá las líneas no traen id, no se pueden
emparejar y cambiaría el IBC. La nota es una sola por empleado y período, así que se puede conservar sin adivinar y sin molestar a
quien guarda.

## Migración

`AddRecurringFrequencyAndPeriodNotes`, en `payroll`, **aditiva** y sin migración de datos:

- `recurring_concepts.frequency`: `varchar(32) NOT NULL DEFAULT 'EveryHalf'`, con `CHECK`
  `CK_recurring_concepts_frequency` (los tres nombres). Las filas de hoy quedan en `EveryHalf`.
- `period_notes`: `period_id uuid`, `employee_id uuid`, `text varchar(500) NOT NULL`; clave primaria `(period_id, employee_id)` y FK
  a `periods` con `ON DELETE CASCADE`, como `period_inputs`. El tenant sale del período.

El `Up` no borra ni convierte nada. El `Down` generado quita la columna y la tabla, y con ellas las frecuencias y las notas.

`PayrollPeriodRepository.FindAsync` debe incluir las notas: sin eso, guardar una segunda vez intentaría insertar la misma clave.

## Rollout y vuelta atrás

Hoy hay una réplica con `RollingUpdate` y `maxSurge: 1`: dos versiones conviven un momento.

| Pod viejo, esquema nuevo | Efecto |
|---|---|
| Crea un recurrente | La base pone `EveryHalf` |
| Edita un recurrente `SecondHalf` | Conserva la frecuencia: no nombra la columna |
| Guarda capturas o importa | Conserva la nota: no conoce la tabla |
| Recibe `frequency` o `notes` | **Los ignora sin avisar.** La pantalla nueva sale cuando no quede ningún pod viejo |
| Liquida con un recurrente `SecondHalf` | **Lo aplica en las dos quincenas.** El pod nuevo responde `sourceChanged` y no deja aprobar |

Sin frecuencias distintas de `EveryHalf`, los dos dan la misma huella y no oscilan.

**Volver atrás con frecuencias guardadas:** el código viejo liquida y aprueba de más, sin avisar. No liquides ni apruebes nómina en
ese estado, o desactiva antes esos recurrentes. No corras el `Down`: las notas y las frecuencias se conservan para cuando vuelva la
versión nueva.

**Orden:** 1) este backend, hasta terminar el rollout; 2) la pantalla (tarjeta `[frontend]` al mergear).

## Qué ve el frontend de hoy

- Recibe dos campos nuevos y los ignora: arma sus objetos campo por campo (`QF/services/payroll.api.ts:523-530`).
- Guarda capturas sin `notes` y recurrentes sin `frequency`: conserva los dos.
- Muestra un recurrente `SecondHalf` como si fuera de todas las quincenas, también en «Préstamos». Sólo pasa si alguien lo creó por
  la API.
- Los 422 de `frequency` y `notes` caerían en el error general. No le pueden llegar: no manda esos campos.
- Guardar sin cambiar las líneas ya no desactualiza un Liquidado (D-2).

**La pantalla nueva debe** mandar siempre `frequency`, y `notes` como **texto** (`""` para borrar, no `null`).

## Qué no cambia

El motor y su versión, la huella, la plantilla y la importación de Excel, las 31 columnas del «Resumen de nómina», los permisos, las
rutas, el tope y su estado, las vacaciones y `confirmNoAbsences`. No se construyen calendarios (cada cuatro meses, mes del
cumpleaños), fechas de inicio o fin de un recurrente, ni historial de notas.

## Pruebas (RED antes que GREEN)

**Unitarias**

- `EngineInputFactoryTests`: cada frecuencia en cada quincena; junto con inactivo, agotado y archivado.
- `InputFingerprintTests`: los literales actuales pasan **sin editarse**; la huella de un `SecondHalf` en la segunda es la de un
  `EveryHalf`, y en la primera es la de no tener recurrente.
- Motor, por la fábrica: el ejemplo de este spec; tope en varios meses; proporcional con ingreso el 20; retiro en la primera. Los
  casos de oro no se tocan.
- `PayrollPeriod`: sólo nota en un Liquidado no desactualiza y sube la versión una vez; nota más línea sí; sólo `alreadyPaid` sí;
  reordenar líneas sí; un `outdated` previo no se despeja; nota en Aprobado o Cerrado falla.
- Validadores de `frequency` y `notes` con cada fila de las tablas; `PayrollLabels`.

**Integración**

- Recurrente: `POST` sin campo, `PUT` sin campo conserva, valor desconocido 422 con `errors.frequency`, acumulado tras primera y
  segunda.
- Cambiar la frecuencia con la primera Liquidada da `sourceChanged`; con un Aprobado no cambia nada.
- Nota: ida y vuelta sin capturas, ausente y `null` conservan, `""` borra, segundo guardado, importación no la toca, 501 caracteres,
  `\u0000`, otro tenant, 412.
- Sólo nota en un Liquidado: se puede aprobar sin volver a liquidar, y líneas y huella siguen iguales.
- Auditoría con `notes` sólo si cambió y sin el texto; el Excel exportado no lo contiene.
- Persistencia: `INSERT` en `recurring_concepts` sin la columna (pod viejo).

## Decisiones del owner

| | Pregunta | Recomendación | Alternativa |
|---|---|---|---|
| **D-1** | ¿Qué pasa con la nota si `notes` llega ausente o `null`? | **Conservarla**; se borra con `""`. Es el patrón del repo (`defaultOccasional`) y una pantalla vieja no la pierde | `null` borra y ausente conserva: más literal con la tarjeta, pero nada en el repo distingue hoy ausente de `null` y habría que agregarlo |
| **D-2** | ¿Guardar **sólo la nota** en un Liquidado obliga a volver a liquidar? | **No.** Nada que el motor lea cambió; obligar haría que nadie anote al revisar, que es cuando sirve. Cuesta una comparación en el dominio, y guardar sin cambios deja de desactualizar | Sí, como todo guardado (lo que se eligió para «ya pagado»): sin código nuevo, pero cada nota tardía obliga a liquidar, y en la primera también la segunda |
| **D-3** | ¿La nota sale en el «Resumen de nómina»? | **No:** ese archivo circula fuera de QEP y la nota puede tener datos de salud | Columna 32 «Observaciones»: se parece más al Excel del usuario |
| **D-4** | ¿Un `SecondHalf` se aplica si el contrato termina en la primera quincena? | **No.** Se captura a mano; `finalSettlementPending` ya avisa que hay liquidación final pendiente | Aplicarlo en la última quincena trabajada, como el auxilio mensual: cobra la cuota del préstamo, pero paga un bono que quizá no se causó |
| **D-5** | Un proporcional que paga una vez al mes, ¿se mide con los días de esa quincena o del mes? | **De la quincena (÷ 15)**, la regla de hoy. Sin cambio en el motor | Del mes (÷ 30): más justo para un valor mensual, pero toca motor, versión y huella |

**Desviaciones de la tarjeta**, resueltas por convención salvo la última:

1. `frequency` inválida es error de campo, no `payroll.recurring.frequency_invalid`.
2. `PUT` sin `frequency` conserva, no pone `EveryHalf`.
3. `notes: null` conserva, no borra (D-1).

## Arquitectura, permisos y clase

- **Arquitectura:** no cambia. Sin módulos, referencias ni servicios nuevos; no se toca `tests/ArchitectureTests/`.
- **Contrato HTTP:** cambia, sólo con campos opcionales de entrada y campos nuevos de salida. Por eso pide aprobación.
- **Permisos:** ninguno nuevo. La frecuencia, con `payroll.settings.manage`; la nota, con `payroll.period.read` y
  `payroll.period.manage`.
- **Clase: normal.** Dos bloques: frecuencia (con su parte de la migración) y nota. Una sola migración para los dos.
  Con la alternativa de D-5 sería compleja.

Risk: medio. La frecuencia decide si se paga o se descuenta plata, y un backend viejo la ignora. Sin frecuencias nuevas, los montos y
las huellas quedan iguales. Los puntos delicados son la vuelta atrás, cambiar la frecuencia a mitad de mes, la comparación de líneas
que decide si se desactualiza un Liquidado y los datos de salud en la nota.
