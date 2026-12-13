# Nómina: catálogo de conceptos listo de fábrica

Fecha: 2026-12-02. Estado: **aprobado por el owner** el 2026-12-02, con el comentario «Aprobado» en la tarjeta (cubre el spec y D-1 a D-5 como se
recomendaron).
Tarjeta: <https://trello.com/c/912zFsvs>. Se apoya en <https://trello.com/c/aMuVTujS>
([spec](2026-12-02-payroll-ocasionales-design.md)), ya en `develop`.
Verificado sobre `develop` `1a4e0fb2a`; el frontend, sobre su `develop` (`e3a54234`). El texto de la tarjeta es el que trajo el
encargo: no se abrió Trello.

## Pedido del owner (literal)

> «a-7 poner en semilla como lo hace aleluya los ofrece todo de una vez sin que tengas que crearlos»

Sobre los 10 conceptos excluidos:

> «dejarlos fuera»

## Cambio del owner posterior a la aprobación (2026-12-02)

> «Sacar»

Sobre «Día Familia Aux Transporte», porque «día de la familia ya no aplica, lo quitaron en colombia». Los nuevos quedan en 31 y el
total en 43. Donde este documento diga 32 o 44, vale 31 y 43. El UUID `…0003-000000000007` no se reutiliza y los demás no se corren.

## Qué se construye

31 conceptos del sistema nuevos, en código: `SystemConceptKey` y `SystemConcepts`. Con los 12 de hoy son 43. Sin filas por empresa,
sin migración y sin tocar el motor. Una empresa que ya creó uno con el mismo nombre conserva el suyo.

## La tarjeta contra el código

Rutas bajo `src/Modules/Payroll/`: `D/` = `Modules.Payroll.Domain`, `A/` = `Modules.Payroll.Application`,
`I/` = `Modules.Payroll.Infrastructure`.

| La tarjeta dice | El código |
|---|---|
| Se amplía en código, sin filas ni migración | Cierto: `D/SystemConcepts.cs:16-35`, `A/ConceptCatalog.cs:27-45`. `concept_id` es un `uuid` sin FK (`I/Persistence/PayrollDbContext.cs:198` y `:275`) y los `CHECK` miran `kind`, no la clave (`:114`, `:189`) |
| La pantalla reconoce por `systemKey` | Se publica como texto (`A/ConceptCatalog.cs:43`) y **no se guarda en ninguna columna**. Sólo entra en la huella, como texto y sólo en horas (`D/Engine/EngineInput.cs:24`, `A/EngineInputFactory.cs:78`, `A/PayrollJson.cs:17`). Ninguna de las 32 es de horas |
| Editar un propio homónimo chocaría con `EnsureNotASystemName` | **No.** La edición sólo lo llama si cambia el nombre normalizado (`A/SaveConcept.cs:105-108`). Guardar otro campo, o sólo tildes y mayúsculas, ya funciona |
| El conflicto es «mismo nombre y tipo» | **Incompleto.** El Excel busca por nombre **sin mirar el tipo**, y gana el del sistema (`A/ConceptCatalog.cs:59-65`). Un ingreso propio «Celular» pasaría a importarse como deducción. Ver D-3 |
| El Excel sería ambiguo con un homónimo | Ganaría el del sistema, sin aviso y con otra clasificación sugerida (`A/Import/InputsImportRowParser.cs:65`, `:158` y `:190`) |
| Retefuente, AFC, AVC y pensiones voluntarias no cambian bases | Cierto: `D/Engine/DeductionRule.cs:8-24` sólo redondea, y se resta al final (`D/Engine/PayrollEngine.cs:40` y `:59-61`) |
| Orden por tipo, con los de hoy primero | Hoy es el orden literal de `All`. «Otra deducción» pasa de la posición 12 a la 33: hay pruebas que la buscan por índice (ver «Pruebas») |
| Los ocasionales vienen marcados | La forma ya existe: `DefaultOccasional` (`D/SystemConcepts.cs:13`). **Consecuencia:** no se pueden crear como recurrentes (`A/SaveRecurringConcept.cs:81-84`, D-5 del spec anterior) |
| Cada empresa recibe 44 | Cierto si no tiene homónimos activos; por cada uno, se ofrece uno menos del sistema |

**Nombres.** `PayrollText.Fold` (`D/PayrollText.cs:14`) quita tildes, mayúsculas y espacios de más. Los 44 nombres normalizados son
distintos, también entre tipos. El más largo tiene 59 caracteres; el límite de un nombre propio es 80
(`A/PayrollRequestValidators.cs:28`).

**Motor.** `PayrollEngine.Version` **no cambia** (sigue en `2026.12.1`): no cambia ninguna regla (R-26). La huella tampoco: depende de
lo capturado, no del catálogo.

## La lista (contrato con el frontend)

Los 12 de hoy no cambian de UUID, clave ni nombre. Todos con `defaultOccasional: false`:

| Clave | UUID | Nombre | Tipo | Constitutivo |
|---|---|---|---|---|
| `ExtraDay` | `00000000-0000-0000-0001-000000000001` | Hora extra diurna | `Overtime` | `null` |
| `ExtraNight` | `00000000-0000-0000-0001-000000000002` | Hora extra nocturna | `Overtime` | `null` |
| `NightSurcharge` | `00000000-0000-0000-0001-000000000003` | Recargo nocturno | `Overtime` | `null` |
| `SundaySurcharge` | `00000000-0000-0000-0001-000000000004` | Recargo dominical y festivo | `Overtime` | `null` |
| `ExtraSundayDay` | `00000000-0000-0000-0001-000000000005` | Hora extra dominical diurna | `Overtime` | `null` |
| `ExtraSundayNight` | `00000000-0000-0000-0001-000000000006` | Hora extra dominical nocturna | `Overtime` | `null` |
| `NightSundaySurcharge` | `00000000-0000-0000-0001-000000000007` | Recargo nocturno dominical | `Overtime` | `null` |
| `Commissions` | `00000000-0000-0000-0002-000000000001` | Comisiones | `Income` | `true` |
| `PrestationalBonus` | `00000000-0000-0000-0002-000000000002` | Bonificación prestacional | `Income` | `true` |
| `SalaryAdvance` | `00000000-0000-0000-0002-000000000003` | Anticipo de salario | `Income` | `null` |
| `OtherIncome` | `00000000-0000-0000-0002-000000000004` | Otros ingresos | `Income` | `null` |
| `OtherDeduction` | `00000000-0000-0000-0003-000000000001` | Otra deducción | `Deduction` | `null` |

**Ingresos nuevos** (`Income`, todos con `defaultSalaryConstitutive: false`):

| Clave | UUID | Nombre | Ocasional |
|---|---|---|---|
| `ChristmasBonus` | `00000000-0000-0000-0002-000000000005` | Aguinaldo | `false` |
| `ServiceBonusAdjustment` | `00000000-0000-0000-0002-000000000006` | Ajuste Prima de Servicios | `false` |
| `ComputerRental` | `00000000-0000-0000-0002-000000000007` | Alquiler Equipo de Cómputo | `false` |
| `FoodAllowance` | `00000000-0000-0000-0002-000000000008` | Auxilio de Alimentación | `false` |
| `EducationAllowance` | `00000000-0000-0000-0002-000000000009` | Auxilio de Estudio | `false` |
| `MobilityAllowance` | `00000000-0000-0000-0002-000000000010` | Auxilio de movilización | `false` |
| `HealthAllowance` | `00000000-0000-0000-0002-000000000011` | Auxilio de Salud | `false` |
| `WorkToolsAllowance` | `00000000-0000-0000-0002-000000000012` | Auxilio Elementos de Trabajo | `false` |
| `DiscretionaryBonus` | `00000000-0000-0000-0002-000000000013` | Bonificación a mera liberalidad | `false` |
| `PerformanceBonus` | `00000000-0000-0000-0002-000000000014` | Bonificación extralegal por desempeño | `false` |
| `NonPrestationalBonus` | `00000000-0000-0000-0002-000000000015` | Bonificación no prestacional | `false` |
| `GroceryVoucher` | `00000000-0000-0000-0002-000000000016` | Bono canasta | `false` |
| `WorkClothing` | `00000000-0000-0000-0002-000000000017` | Dotación | `false` |
| `ProfessionalFees` | `00000000-0000-0000-0002-000000000018` | Honorarios | `false` |
| `OtherNonPrestationalIncome` | `00000000-0000-0000-0002-000000000019` | Otros ingresos no prestacionales | `false` |
| `Referral` | `00000000-0000-0000-0002-000000000020` | Referido | `false` |
| `BenefitsTrainReferral` | `00000000-0000-0000-0002-000000000021` | Tren de Beneficios / Referido | `false` |
| `OccasionalBonus` | `00000000-0000-0000-0002-000000000022` | Bonificación ocasional | **`true`** |
| `ProfitSharing` | `00000000-0000-0000-0002-000000000023` | Participación de Utilidades | **`true`** |
| `ExtralegalBonuses` | `00000000-0000-0000-0002-000000000024` | Primas extralegales | **`true`** |
| `OccasionalTravelAllowance` | `00000000-0000-0000-0002-000000000025` | Viáticos ocasionales | **`true`** |

**Deducciones nuevas** (`Deduction`, `defaultSalaryConstitutive: null`, `defaultOccasional: false`):

| Clave | UUID | Nombre | Grupo en la tarjeta |
|---|---|---|---|
| `AfcContribution` | `00000000-0000-0000-0003-000000000002` | Aportes voluntarios a cuentas AFC | Deducciones |
| `AvcContribution` | `00000000-0000-0000-0003-000000000003` | Aportes voluntarios a cuentas AVC | Deducciones |
| `VoluntaryPensionFund` | `00000000-0000-0000-0003-000000000004` | Aportes voluntarios a fondos de pensiones (no obligatorias) | Deducciones |
| `VoluntaryMandatoryPensionFund` | `00000000-0000-0000-0003-000000000005` | Aportes voluntarios a fondos de pensiones obligatorias | Deducciones |
| `MobilePhone` | `00000000-0000-0000-0003-000000000006` | Celular | Deducciones |
| `EmployeeLoan` | `00000000-0000-0000-0003-000000000008` | Préstamo a Empleado | Deducciones |
| `IncomeTaxWithholding` | `00000000-0000-0000-0003-000000000009` | Retención en la Fuente | Deducciones |
| `BeneficiarySocialSecurity` | `00000000-0000-0000-0003-000000000010` | Seguridad Social Beneficiario | Deducciones |
| `FreeInvestmentLoan` | `00000000-0000-0000-0003-000000000011` | Libre Inversión | **Préstamos** |
| `Loan` | `00000000-0000-0000-0003-000000000012` | Préstamo | **Préstamos** |

- **Préstamos para la pantalla:** `FreeInvestmentLoan` y `Loan`. `EmployeeLoan` va en deducciones, como en la tarjeta. El grupo no
  viaja en el DTO. **Retefuente:** `IncomeTaxWithholding`.
- Los UUID son literales: después de `…000000000009` sigue `…000000000010`, no `…00000000000a`.
- Las claves nuevas van al final del enum. El orden de `SystemConcepts.All` es: horas, ingresos (los 4 de hoy y luego los nuevos) y
  deducciones («Otra deducción» y luego las nuevas). El DTO conserva ese orden y pone después los propios, como hoy.
- **Ninguno se quita ni cambia de UUID o clave después de desplegar:** un id desconocido hace fallar la liquidación
  (`A/EngineInputFactory.cs:140-141`). El nombre y las sugerencias sí se pueden corregir: cada línea guarda su propia clasificación.

## Homónimos propios

`SystemConcept` suma `bool YieldsToOwn`: `true` en los 32 nuevos y `false` en los 12 de hoy. No sale en el DTO.

**Regla 1, no ofrecerlo.** Un concepto con `YieldsToOwn` no sale en `ToDtos()` mientras la empresa tenga un propio **activo** del mismo
tipo y nombre normalizado. `Find(id)` **sí** lo resuelve siempre, sin marcarlo archivado: lo ya capturado sigue liquidando y se puede
volver a guardar.

**Regla 2, buscar por nombre** (`FindActiveByName`, sin mirar el tipo). Gana el primero de: los 12 de hoy, los propios activos, los 32
nuevos. Así ningún Excel que hoy funciona cambia de concepto.

| Situación | Qué pasa |
|---|---|
| Propio activo homónimo al desplegar | Conserva capturas, recurrentes, sugerencias y Excel. El del sistema no se ofrece |
| Editarlo sin cambiar el nombre | Funciona, como hoy |
| Renombrarlo | Aparece el del sistema. Volver al nombre anterior da 409 `payroll.concept.name_taken` |
| Archivarlo | Aparece el del sistema, en la pantalla y en el Excel, **con las sugerencias del sistema**, que pueden ser otras. Las líneas guardadas con el propio se conservan (`A/ArchivedLineQuota.cs`). Sus recurrentes dejan de aplicar desde la quincena siguiente y **no se pasan solos**: se crean de nuevo, con el acumulado en cero |
| Reactivarlo | Permitido (D-2). El del sistema se deja de ofrecer; sus capturas y recurrentes siguen aplicando |
| Hay capturas con los dos | Son dos conceptos con el mismo nombre: dos líneas, cada una con su clasificación. No se unen |
| Crear uno propio con nombre del sistema y mismo tipo | 409 `payroll.concept.name_taken`, como hoy, ahora también con los 32 nombres. Para otra clasificación se elige al capturar, o se crea con otro nombre |
| Homónimo de **otro** tipo | Los dos se ofrecen en pantalla. En Excel gana el propio (D-3); el del sistema se captura por pantalla |
| Ya estaba archivado al desplegar | Se ofrece el del sistema. Su nombre en Excel daba `payroll.import.row.concept_not_found` y ahora entra con el del sistema |

**Plantilla de Excel.** Hoy quita repetidos con `CurrentCultureIgnoreCase`, que distingue tildes
(`A/Import/InputsImportHandlers.cs:52-57`): «Prestamo» y «Préstamo» de distinto tipo saldrían los dos y se importarían como el mismo.
Pasa a listar sólo los conceptos del DTO que `FindActiveByName` resuelve a sí mismos: lo que se elige es lo que se importa. El «Resumen
de nómina» no cambia: no tiene columnas por concepto (`A/Excel/PayrollColumnLayouts.cs:32`).

## Qué no calcula

- Retefuente, AFC, AVC y pensiones voluntarias son un valor que se digita y se resta. No bajan el IBC ni una base de retención, que no
  existe. El cálculo es otro proyecto y deberá decidir qué hace con las líneas manuales.
- «Ajuste Prima de Servicios» no toca la provisión de prima.
- Los préstamos no manejan saldo ni interés; un recurrente con tope (`cap`) cubre las cuotas.

## Contrato HTTP

**No cambia la forma:** rutas, campos, permisos y códigos de error son los de hoy. **Sí cambia el contenido**, y por eso pide
aprobación:

- `GET …/settings`, `concepts[]`: 44 del sistema en vez de 12, con el orden y las claves de arriba, menos los que ceden ante un propio
  (D-1).
- `POST` y `PUT …/concepts`: el 409 `payroll.concept.name_taken` alcanza 32 nombres más.
- Editar o archivar un id nuevo: 422 `payroll.concept.system_readonly`, como los de hoy.
- `POST` de recurrente con uno de los 4 ocasionales: 422 en `conceptId`.
- Las capturas aceptan los ids nuevos; el Excel, sus nombres.

## Qué ve el frontend de hoy

Su `develop` filtra por tipo y `archived`, y no usa las claves. Aguanta los 44 sin cambios (rutas bajo `src/features/payroll/`):

- **Novedades:** los desplegables pasan a 25 ingresos y 11 deducciones, sin buscador. Una línea con un concepto que ya no se ofrece se
  ve con su nombre y «(archivado)», y se puede volver a guardar (`components/capture-sheet.tsx:154-170`).
- **Configuración:** 44 filas «Del sistema», sin acciones (`components/concepts-table.tsx:63-110`).
- **Recurrentes:** ofrece los 4 ocasionales y el backend los rechaza con 422 en el concepto
  (`components/recurring-concepts-tab.tsx:95-97`).
- **Ocasionales:** no lee `defaultOccasional` (`toConcept`, `services/payroll.api.ts`). «Viáticos ocasionales» capturado ahí queda **no
  constitutivo** y entra al 40 %. Si entró por Excel como ocasional, esa pantalla no puede guardar al empleado (D-2 del spec anterior).

Por eso la pantalla de novedades (<https://trello.com/c/4r5R9XTj>) sale antes que este catálogo. Le conviene tener buscador y no ofrecer
los `defaultOccasional` como recurrentes.

## Despliegue

**Orden:** 1) ocasionales (`aMuVTujS`); 2) pantalla de novedades (`4r5R9XTj`); 3) este catálogo.

**Pod viejo que encuentra un id nuevo,** durante el `RollingUpdate` (una réplica, `maxSurge: 1`) o tras volver atrás:

| Operación en el pod viejo | Resultado |
|---|---|
| Capturar o crear un recurrente con él | 422 «El concepto no existe.» No escribe |
| Excel con su nombre | Error de fila `payroll.import.row.concept_not_found`. No escribe |
| Ver un Borrador | Funciona, con el nombre de la línea vacío (`A/PeriodComposer.cs:84`); volver a guardar al empleado da 422 |
| Liquidar, o ver un **Liquidado** (recalcula la huella, `A/PeriodApprovals.cs`) | **500**, si un empleado liquidable tiene una captura o un recurrente activo con él |
| Ver un Aprobado o Cerrado | Funciona: sale de su foto |
| Cambios de vacaciones que replanean esa quincena (`A/VacationLocks.cs`) | **500** |
| Crear un propio con uno de los 32 nombres | Lo permite; el pod nuevo lo trata como homónimo |

No se pierde ningún dato: al volver la versión nueva todo funciona. **Tras desplegar, se corrige hacia adelante.** Si hay que volver
atrás, primero se cuentan las filas de `payroll.period_inputs` y `payroll.recurring_concepts` con un id nuevo; si hay, la nómina de esas
empresas queda parada hasta redesplegar. Nunca se borran ni se reescriben. Ver D-4.

## Migración, arquitectura y permisos

- **Migración: ninguna.** No hay columna, enum ni `CHECK` que conozca las claves, y no se crean, cambian ni borran filas.
- **Arquitectura:** no cambia. Sin módulos, referencias ni servicios nuevos; no se toca `tests/ArchitectureTests/`.
- **Permisos:** ninguno nuevo.
- **Se desvía de la tarjeta** sólo en agregar lo que ella no cubre: el homónimo de otro tipo (regla 2) y la lista de la plantilla.

## Pruebas (RED antes que GREEN)

**Unitarias**

- `SystemConceptsTests`: los 44 con UUID, clave, nombre, tipo, constitutivo, ocasional y orden literales; nombres normalizados únicos;
  sólo 4 ocasionales.
- `ConceptCatalogTests`: homónimo activo (con otras tildes y mayúsculas), archivado, reactivado, de otro tipo y de otra empresa. En cada
  uno, qué sale en `ToDtos()`, qué da `FindActiveByName` y que `Find` resuelve los dos. Una deducción propia «Comisiones» sigue
  perdiendo en Excel ante el ingreso de hoy.
- `InputsImportRowParserTests`: un homónimo usa el id y las sugerencias del propio; «Viáticos ocasionales» sin marca queda ocasional.
- La huella de un empleado con un propio homónimo es un literal calculado antes del cambio; el motor sigue en `2026.12.1`.

**Integración**

- Empresa nueva: 44 en orden.
- Con un propio homónimo sembrado por el repositorio (por la API ya da 409): se edita, se archiva, se reactiva, se importa por Excel y
  liquida igual; la plantilla lo trae una sola vez.
- Crear la deducción «prestamo»: 409. Editar o archivar un id nuevo: 422. Recurrente con «Primas extralegales»: 422.
- Capturar y liquidar un no constitutivo, un ocasional y «Retención en la Fuente»: la retención no cambia el IBC.

**Pruebas de hoy que cambian**

- Cuentan 12 o ubican por posición: `PayrollSettingsApiTests.cs:82`, `:160-164` y `:231-233`; `ConceptCatalogTests.cs:59-70` y
  `:136-143`; `SystemConceptsTests.cs`.
- Usan `SystemConcepts.All[11]` o `All[^1]` como «Otra deducción»: `PayrollPersistenceTests.cs:134` y `:534`,
  `PayrollPeriodTests.cs:92`, `PayrollEngineTests.cs:211-285`. Pasan a buscar por clave.
- Crean «Auxilio de alimentación» por la API, que ahora da 409: `PayrollSettingsApiTests.cs:93` y `:257`. Usan otro nombre.

## Decisiones del owner

| | Pregunta | Recomendación | Alternativa |
|---|---|---|---|
| **D-1** | ¿Cómo se «deja de ofrecer» el del sistema ante un homónimo activo? | **No enviarlo** en `concepts[]`: la pantalla no tiene que saber la regla | Enviarlo con `archived: true`: se ven los 44, pero dice «Archivado» de algo que nadie archivó ni puede reactivar |
| **D-2** | ¿Se puede reactivar un propio cuyo nombre ya usa el sistema? | **Sí**, como hoy: vuelve a mandar el propio y lo capturado con el otro se conserva | 409 al reactivar: evita tener los dos en uso, pero obliga a renombrar el propio |
| **D-3** | En Excel, ¿quién gana si el propio homónimo es de otro tipo? | **El propio**, frente a los 32 nuevos: los archivos de hoy no cambian. Los 12 de hoy siguen ganando | Que gane siempre el del sistema: una sola regla, pero un ingreso propio «Celular» se volvería deducción sin aviso |
| **D-4** | ¿Un despliegue o dos? | **Uno**, y corregir hacia adelante: una réplica, ventana corta y sin pérdida de datos | Dos: primero una versión que los reconoce sin ofrecerlos, luego la que los ofrece. Se puede volver de la segunda a la primera sin 500, a cambio de otra salida |
| **D-5** | ¿Se espera la revisión del contador? | **Para implementar, no; para producción, sí:** las sugerencias se corrigen después, pero un concepto usado ya no se puede quitar | Desplegar y ajustar después: lo ya capturado conserva la clasificación con la que entró |

## Aviso para el contador (sin decidirlo aquí)

Las sugerencias son las de la tarjeta. Conviene que revise:

- **«Auxilio Elementos de Trabajo»** (no constitutivo): según el criterio de la UGPP citado en el spec anterior, lo que se entrega para
  trabajar no entra en el total del 40 %, y aquí sí entra.
- **«Primas extralegales»** (ocasional): si son pactadas no serían ocasionales, y quedarían fuera de la base sin sustento.
- **«Honorarios»** dentro de nómina: suelen corresponder a prestación de servicios, no a un contrato laboral.
- Además, al revisar la lista: **«Bonificación a mera liberalidad»** (entra como no constitutiva y no como ocasional),
  **«Bonificación extralegal por desempeño»** (puede remunerar el servicio), y **«Ajuste Prima de Servicios»** y **«Dotación»** (si son
  prestaciones sociales, confirmar si deben ir al 40 %).

## Riesgos

- **Volver atrás con los nuevos en uso** detiene la liquidación de esas empresas (D-4).
- **Sugerencia equivocada usada en masa:** al venir de fábrica parece validada. La clasificación sigue siendo de quien captura.
- **Archivar un homónimo** hace que el mismo Excel tome la sugerencia del sistema. La vista previa muestra la clasificación.
- **Retefuente manual** confundida con un cálculo: la pantalla debe decir que el valor se digita.
- **Nombres parecidos** («Préstamo», «Préstamo a Empleado»; «Referido», «Tren de Beneficios / Referido»): no chocan, pero confunden.

Clase: **normal**. Pocos archivos, sin migración ni cambios de motor; lo delicado son las dos reglas de homónimos y las pruebas por
posición.

Risk: medio. No cambia fórmulas, huellas ni filas, y una empresa con homónimos liquida igual. Lo delicado es volver atrás con conceptos
nuevos en uso y que una sugerencia legalmente discutible se use en masa.

## Cierre de D-5 sin el contador (2026-12-13)

Decisión del owner: el catálogo se acepta como está y no espera la revisión del contador antes de producción
([spec](2026-12-13-payroll-work-accident-floor-design.md), tarjeta <https://trello.com/c/4nHtSCxZ>). El aviso de arriba queda como
nota, no como bloqueo.
