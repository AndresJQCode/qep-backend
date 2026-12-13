# Nómina: ausencias (incapacidades y licencias) por rango

Fecha: 2026-12-03. Estado: **aprobado por el owner en la tarjeta; R1 y R2 construidas; R3 (A-1 a A-7) en construcción** (contrato HTTP, D-10 a D-19 y
las respuestas propuestas a C-1 a C-10). **Investigar no equivale a la validación del contador:** el riesgo de R2 sigue
alto. Tarjeta: <https://trello.com/c/zhlQpwV5>. Verificado sobre `develop` `1e4dd4c84`; la rama hermana, sobre
`336cc3872`; el frontend, sobre su `develop` y el análisis `57ab7caf`. Es el «proyecto 2» del spec
`2026-11-21-nomina-periodo-y-motor-design.md`.

## Pedido del owner (literal, tarjeta kP2NpYlY)

> «en la ruta /payroll en la modal “Novedades de {EMPLEADO}” faltan campos, quiero que analises el excel adjunto para
> identificar que campo faltan en qep, elabora un análisis antes de implentar (…) la nomnina de qep debe dar el mismo
> resultado que si se usara el excel revisa calculos que se hacen en excel compara. Investiga como lo hacen los
> grandes de colombia y compara con qep. Crea tarjetas para el backend si es necesario»

> «día de la familia ya no aplica, lo quitaron en colombia»

> «Aprobado» (2026-12-03, al análisis del frontend)

> «cambiar: investiga como funciona hoy día aleluya.com o investiga en páginas de contabilidad» (2026-12-03, a este
> spec)

Los cambios que salen de esa investigación van marcados **[inv.]** con su motivo.

**Ya aprobado, no se reabre:** D-1 (incapacidad común, laboral, maternidad, paternidad, licencia remunerada y no
remunerada; sin día de la familia; suspensión y luto después) y D-3 a D-9 con la recomendación del frontend. De ésas
tocan este spec D-3 (valor legal, con opción de empresa «completar al 100 %» en línea aparte, previa validación del
contador) y D-8 (resumen de ausencias al liquidar, sin casilla). Las decisiones nuevas empiezan en D-10 para no chocar
con esos números.

## La tarjeta contra el código

Rutas bajo `src/Modules/Payroll/`: `D/` = `Modules.Payroll.Domain`, `A/` = `.Application`, `I/` = `.Infrastructure`.

| La tarjeta dice | El código |
|---|---|
| `payroll.absence.type_invalid` | **No hace falta.** El enum llega como `string?` y el validador responde 422 `validation.failed` con `errors.type` (`A/VacationValidators.cs`, `A/EnumNames.cs`) |
| `payroll.absence.overlaps` | El precedente es `payroll.vacation.overlap`, 409 (`PayrollErrorCodes.Conflicts`). Se usa `payroll.absence.overlap`, 409 |
| `payroll.absence.period_closed` | Ya existe `payroll.period.not_editable` (422), el que usan capturas y vacaciones. Se reutiliza |
| `paidBy` es un solo valor | **No alcanza.** Una incapacidad común tiene dos pagadores: días 1 y 2 el empleador, desde el 3 la EPS. Va como lista |
| La base del tope del auxilio usa las ausencias | **Sería un error.** `MonthIncomeRule` parte de `salaryInForce`, el salario mensual **completo**, que ya incluye esos días. Ver D-17 |
| Se puede copiar el bloqueo de vacaciones | **No tal cual.** `VacationLocks.WouldChangeAsync` trata «sin huella» (empleado bloqueado) como «no cambia». Ver «Períodos» |
| `WorkedDaysRule` siempre da 15 | Cierto sólo si el contrato cubre la quincena entera; si no, cuenta días reales hasta 15 |

Aprendices, salario integral, medio tiempo, contratistas, pensionados y exentos de pensión **no los liquida el motor**
(`A/PayrollEligibility.cs`): salen excluidos. No se les registran ausencias (422 `payroll.employee.not_liquidable`,
mirando la quincena que contiene el inicio, como las vacaciones `Qep`).

## Lo legal

Consultado el 2026-12-03 con un lector web que resume las páginas. Los textos del CST 188, la Ley 2101 y la sentencia
del Consejo de Estado sólo se vieron en el extracto del buscador. **El contador confirma la redacción vigente.** Lo
nuevo está en «Cómo lo hacen otros» y en «Preguntas y respuesta propuesta».

| Tema | Norma y fuente | Estado |
|---|---|---|
| Valor de la incapacidad común | CST art. 227: dos tercios del salario los primeros 90 días y la mitad hasta 180 ([MinSalud, 2024](https://normograma.supersalud.gov.co/compilacion/docs/concepto_minsaludps_1359171_2024.htm)). Nunca menos del mínimo ([C-543/2007](https://www.corteconstitucional.gov.co/relatoria/2007/C-543-07.htm)) | Norma; fracción y base, C-1 |
| Quién paga | D. 780/2016 art. 3.2.1.10 par. 1: días 1 y 2 el empleador, desde el 3 la EPS; laboral, la ARL desde el día siguiente al accidente o diagnóstico ([texto](https://cancilleria.gov.co/sites/default/files/Normograma/docs/decreto_0780_2016_pr057.htm)). Del 181 al 540, el fondo de pensiones ([MinSalud, 2024](https://www.minsalud.gov.co/Normatividad_Nuevo/Concepto%20Jur%C3%ADdico%202024424001742752%20de%202024.pdf), leído sólo en el extracto del buscador) | Norma; después del 180, C-3 |
| Prórroga | D. 780/2016 art. 2.2.3.3.2 par. 1: misma enfermedad o relacionada, sin interrupción mayor a 30 días calendario. Art. 2.2.3.3.1: el IBC es el del mes anterior al inicio de la **inicial** ([D. 2126/2023](https://jurinfo.jep.gov.co/Normograma/Compilacion/docs/decreto_2126_2023.htm), que sustituyó esos capítulos del D. 1427/2022) | Norma |
| IBC en incapacidad y maternidad | D. 780/2016 arts. 3.2.1.10 y 3.2.5.1: el **valor** de la incapacidad o licencia, sin bajar del mínimo (misma fuente del art. 3.2.1.10) | Norma; con «completar al 100 %», C-2 |
| Incapacidad laboral | Ley 776/2002 art. 3: 100 % del salario base de cotización; la ARL asume la parte del empleador en salud y pensión ([texto](https://cancilleria.gov.co/sites/default/files/Normograma/docs/ley_0776_2002.htm)) | Norma; cómo se registra, C-6. **[inv.]** Base: el último IBC pagado a la ARL antes del inicio ([Ley 1562/2012 art. 5 par. 2](https://cancilleria.gov.co/sites/default/files/Normograma/docs/ley_1562_2012.htm)); el promedio de seis meses es para las demás prestaciones |
| Maternidad y paternidad | CST art. 236: 18 y 2 semanas, la de maternidad con el salario al iniciar ([Ley 2114/2021](https://cancilleria.gov.co/sites/default/files/Normograma/docs/ley_2114_2021.htm)). La EPS liquida con el IBC del día uno (D. 780 art. 2.2.3.2.18); paternidad, el del mes del nacimiento (2.2.3.2.8) | Norma; base y parafiscales, C-7 |
| Licencia remunerada | D. 780/2016 art. 3.2.5.1: salud y pensión completas sobre el último salario base reportado antes de empezar. Ley 21/1982 art. 17: los descansos remunerados son base parafiscal (spec de vacaciones) | Norma; ARL, C-4 |
| Licencia no remunerada | CST art. 53: no hay salario y se puede descontar de vacaciones y cesantías ([texto](https://leyes.co/codigo_sustantivo_del_trabajo/53.htm)). Salud: sólo el empleador, sobre el último salario base (D. 780 art. 3.2.5.2). Pensión: **sin regla única**; [CSJ SL932-2018](https://normativa.colpensiones.gov.co/colpensiones/docs/csj_scl_sl932_2018_2018.htm) no obligó al empleador en un caso de 1981-1984; [Gerencie](https://www.gerencie.com/licencias-no-remuneradas.html) recomienda pactarlo | Interpretación, C-5 |
| ARL | D. 1072/2015 art. 2.2.4.2.1.6: no se causa en incapacidad, vacaciones ni licencia **no** remunerada ([D. 1528/2015](https://cancilleria.gov.co/sites/default/files/Normograma/docs/decreto_1528_2015.htm)) | Norma; no nombra la remunerada. **[inv.]** La UGPP la saca de la base de ARL (C-4) |
| Parafiscales | Incapacidad: no; maternidad: sí, según [MinProtección 236602/2009](https://accounter.co/normatividad/conceptos/pago-de-parafiscales-durante-el-periodo-de-incapacidad). **[inv.]** El Consejo de Estado ([19-08-2021](https://vlex.com.co/vid/sentencia-n-25000-23-896194109), leído en resumen) excluye el auxilio por incapacidad; que excluya también la maternidad es lectura de terceros | Incapacidad, jurisprudencia; maternidad, C-7 |
| Prestaciones en incapacidad | No suspende el contrato; la prima, sobre el salario devengado ([MinTrabajo 43865/2023](https://www.gydconsulting.com/derecho-a-prima-de-servicios-en-incapacidad-laboral-concepto-mintrabajo-radicado-n-02ee2023410600000043865/)) | Interpretación, C-8 |
| Incapacidad en vacaciones | CST art. 188: la interrupción justificada no quita el derecho a reanudarlas ([texto](https://estatuto.co/cst/188)) | Norma; ver D-11. **[inv.]** El D. 780 art. 2.2.3.3.8 (D. 2126/2023) es más fuerte: la incapacidad común **interrumpe** las vacaciones y se reanudan al día siguiente de terminar |
| Día de la familia | Ley 2101/2021 art. 6: al completar la reducción de la jornada (42 h, 2026-07-15) el empleador queda exonerado ([texto](https://funcionpublica.gov.co/eva/gestornormativo/norma.php?i=166506)). Coincide con lo que dijo el owner | Norma |

## Cómo lo hacen otros [inv.]

Consultado el 2026-12-03, sólo páginas públicas, con un lector que resume; los PDF de UGPP y MinSalud se leyeron en su
texto. Las páginas de Nominapp muestran títulos de Aleluya: se cuentan como una sola fuente. «s. f.» es sin fecha
exacta (gran parte de la ayuda de Aleluya dice sólo «hace más de 3 semanas»). Si un blog contradice a la norma o a la
UGPP, mandan éstas, y se dice.

| Tema | Aleluya | Otros |
|---|---|---|
| Base de la incapacidad | IBC del mes anterior al inicio de la **inicial**, común y laboral ([A1], s. f.); se puede teclear otra base por novedad ([A2], 27-07-2026) | Buk: sueldo o IBC anterior, según configuración; con el mes anterior parcial, IBC ÷ días trabajados ([B1], 17-09-2026) |
| Días 1-90 | Tres opciones por empresa: 66,67 % desde el día 1; 100 % los días 1-2 y 66,67 % después; 100 % los 90 ([A3], 06-07-2026). No publica cuál viene por defecto | Siigo: 100 % los días 1-2 en su ejemplo ([S1], s. f.). Buk: 66,67 o 100 % los días 1-2, y complemento en línea aparte. Alegra: 100, 66,66 o 50 %, tecleado ([L1], s. f.) |
| Días 91-180 | Se contradice: 50 % en el blog ([A4], 12-11-2026) y 66,67 % del 3 al 180 en la ayuda ([A5], s. f.) | Buk, 50 %. MinSalud, 50 % ([M1], 2024) |
| Día 181 en adelante | Fondo de pensiones; siguen salud, pensión, cesantías y prima ([A5]) | Buk no genera pago. Gerencie: fondo, 50 % ([G1], s. f.) |
| Piso del mínimo | Lo cita por la C-543/2007 ([A6], s. f.) | Alegra y Buk lo aplican; MinSalud lo exige |
| Prórroga | Misma enfermedad o relacionada, 30 días calendario, la marca la persona; los días 1-2 no se repiten y la original no se borra si tiene prórroga ([A7], 28-07-2026) | Igual: D. 780 art. 2.2.3.3.2. Coincide con `extensionOf` |
| IBC y aportes en incapacidad | IBC = valor pagado; salud y pensión sí; ARL, caja, SENA e ICBF no ([A6]) | Siigo, igual. Alegra, igual en salud, pensión y ARL. Buk: IBC = pago del comprobante |
| Incapacidad laboral | 100 % del IBC, paga la ARL ([A4]) | Buk carga el primer día a la empresa. Gerencie: la empresa paga la PILA y la ARL le reembolsa su parte ([G2], 14-09-2026) |
| Maternidad y paternidad | Salario al iniciar; si varió, promedio del último año; 126 y 14 días ([A8], [A9], s. f.). IBC = valor; sin ARL ni parafiscales ([A10], s. f.) | Siigo Pyme menciona el promedio de 12 meses (sólo extracto). Gerencie: sin parafiscales ([G3], 14-09-2026) |
| Licencia remunerada | Salario vigente ([A1]); parafiscales sí, ARL no ([A11], s. f.) | Siigo: salud y pensión con el IBC anterior, parafiscales sí, ARL no ([S2], s. f.). Buk: IBC anterior |
| Licencia no remunerada | La empresa paga salud (8,5 %) y pensión sobre el último salario; asumir la parte del trabajador en pensión es configurable (12 o 16 %); sin ARL ni parafiscales ([A12], [A13], s. f.) | Siigo: la empresa asume también la parte del trabajador ([S3], s. f.). Gerencie: en pensión no hay obligación expresa, pactarlo ([G4], 25-09-2026) |
| Prestaciones | La no remunerada resta en cesantías y vacaciones; en prima no, por defecto (configurable) ([A12]). Incapacidad: último salario devengado ([A5]); el auxilio no es base ([A4]) | Gerencie: el salario anterior a la incapacidad, no el auxilio ([G5], 28-09-2026) |
| Día 31 y febrero | Las novedades van por días **calendario** reales; el mes es de 30 ([A14], s. f.) | MinSalud: incapacidad laboral sólo el 31 = 29 trabajados y 1 de IRL ([M2], 17-04-2026). Gerencie omite el 31, en un comentario ([G6], s. f.) |
| Nómina ya cerrada | El período anterior se edita directo; los más viejos, activando «edición de periodos históricos» ([A15], 18-06-2026). La nómina electrónica queda «Modificada» y se reenvía ([A16], sólo extracto) | Buk: «fecha de aplicación» distinta de la de inicio |
| Cruce con vacaciones | **No lo documenta** | Actualícese: se suspenden y se retoman ([C1], 25-05-2026) |
| Recobro | La empresa paga y cobra a la EPS. La cuenta contable no está documentada; ofrece revisar lo no cobrado (material comercial) | CTCP 0214/2025: días 1-2, gasto; el resto, cuenta por cobrar si hay certeza razonable ([C2], 25-05-2026). Gerencie da el asiento ([G7], 10-10-2026) |

De World Office y Accounter no se obtuvo detalle útil. No se vieron pantallas de ninguno: esto es lo que publican.

**SMMLV 2026:** 1.750.905. El D. 1469/2025 fue suspendido el 12-02-2026, el
[D. 159/2026](https://cancilleria.gov.co/normograma/compilacion/docs/decreto_0159_2026.htm) fijó el mismo valor y la
prensa dice que luego revivió el original (todo visto en extractos). La cifra no cambió; no se encontró sentencia de
fondo.

[A1]: https://ayuda.aleluya.com/es/articles/15059426-asi-calcula-aleluya-el-salario-base-de-incapacidades-y-licencias
[A2]: https://ayuda.aleluya.com/es/articles/15036343-como-edito-el-salario-promedio-para-el-calculo-de-vacaciones-incapacidades-o-licencias
[A3]: https://ayuda.aleluya.com/es/articles/15060828-cambia-el-porcentaje-de-pago-de-las-incapacidades-de-tu-compania
[A4]: https://aleluya.com/blog/nomina/pago-de-incapacidades/
[A5]: https://ayuda.aleluya.com/es/articles/15860154-conoce-que-hacer-cuando-una-incapacidad-supera-los-540-dias
[A6]: https://ayuda.aleluya.com/es/articles/15060365-conoce-como-son-los-aportes-a-seguridad-social-y-parafiscales-durante-el-periodo-de-incapacidad
[A7]: https://ayuda.aleluya.com/es/articles/16098658-como-registrar-una-prorroga-de-incapacidad-en-aleluya
[A8]: https://ayuda.aleluya.com/es/articles/15059433-conoce-como-calcula-aleluya-las-licencias-de-maternidad
[A9]: https://ayuda.aleluya.com/es/articles/15059443-conoce-como-calcula-aleluya-las-licencias-de-paternidad
[A10]: https://ayuda.aleluya.com/es/articles/15060931-aportes-a-salud-pension-y-parafiscales-durante-licencias-de-maternidad-y-paternidad
[A11]: https://ayuda.aleluya.com/es/articles/15060938-asi-cambian-los-aportes-a-seguridad-social-y-parafiscales-cuando-tus-empleados-tienen-novedades
[A12]: https://ayuda.aleluya.com/es/articles/15059450-conoce-como-calcula-aleluya-las-licencias-no-remuneradas-suspensiones-y-ausencia-injustificada
[A13]: https://ayuda.aleluya.com/es/articles/15060799-como-calcular-el-ibc-de-pension-en-caso-de-licencias-no-remuneradas-ausencias-injustificadas-y-suspensiones
[A14]: https://ayuda.aleluya.com/es/articles/15035982-asi-se-liquida-la-nomina-en-febrero-y-por-que-a-veces-veras-30-dias-aunque-el-mes-tenga-28-29-31
[A15]: https://ayuda.aleluya.com/es/articles/15032552-elimina-una-novedad-vacaciones-incapacidad-o-licencia
[A16]: https://ayuda.aleluya.com/es/articles/15033381-como-corregir-una-nomina-electronica-ya-emitida-sin-morir-en-el-intento
[B1]: https://supportcenter.buk.co/hc/es-419/articles/36274923284123-C%C3%A1lculo-de-pago-e-IBC-de-Inasistencias-en-Buk
[S1]: https://siigonube.portaldeclientes.siigo.com/calcular-el-ibc-cuando-hay-novedades-de-incapacidad-en-nomina-pro-plus/
[S2]: https://siigonube.portaldeclientes.siigo.com/calcular-el-ibc-cuando-hay-novedad-de-licencia-remunerada-en-nomina-pro-plus/
[S3]: https://siigonube.portaldeclientes.siigo.com/calcular-el-ibc-cuando-hay-novedad-de-licencia-no-remunerada-en-nomina-pro-plus-solo-nomina/
[L1]: https://ayuda.alegra.com/col/calculo-del-ibc-por-incapacidad
[G1]: https://www.gerencie.com/como-se-liquidan-los-dias-de-incapacidad-por-enfermedad-general.html
[G2]: https://www.gerencie.com/cotizacion-a-seguridad-social-en-periodo-de-incapacidad.html
[G3]: https://www.gerencie.com/parafiscales-en-la-licencia-de-maternidad.html
[G4]: https://www.gerencie.com/seguridad-social-en-licencias-no-remuneradas.html
[G5]: https://www.gerencie.com/incapacidades-laborales-al-promediar-el-salario-variable.html
[G6]: https://www.gerencie.com/como-se-cuentan-los-dias-de-incapacidad.html
[G7]: https://www.gerencie.com/contabilizacion-de-las-incapacidades.html
[C1]: https://actualicese.com/interrupcion-de-las-vacaciones-por-periodo-de-incapacidad-laboral/
[C2]: https://actualicese.com/ctcp-explica-como-es-el-tratamiento-contable-de-las-incapacidades-laborales/
[M1]: https://www.minsalud.gov.co/Normatividad_Nuevo/Concepto%20Jur%C3%ADdico%202024424001742752%20de%202024.pdf
[M2]: https://www.minsalud.gov.co/Atencion-y-servicios-a-la-ciudadania/RespuestasAnonimasPQR/respuesta-al-radicado-202642401258902.pdf
[M3]: https://jurinfo.jep.gov.co/Normograma/Compilacion/docs/decreto_2126_2023.htm
[M4]: https://cancilleria.gov.co/sites/default/files/Normograma/docs/decreto_0780_2016_pr057.htm
[M5]: https://cancilleria.gov.co/sites/default/files/Normograma/docs/resolucion_minsaludps_3016_2017.htm
[T1]: https://www.gydconsulting.com/derecho-a-prima-de-servicios-en-incapacidad-laboral-concepto-mintrabajo-radicado-n-02ee2023410600000043865/
[U1]: https://legalytributarioenlinea.co.pwc.com/Repositorio%20PwC/PDF/Doctrina/UGPP/OTROS-153911-24.pdf
[U2]: https://ugpp.gov.co/sites/default/files/Parafiscales/Cartilla-anexo-detallado-empleadores-V4.pdf
[U3]: https://www.ugpp.gov.co/sites/default/files/Parafiscales/ABECE-Pago-Correcto-Empleadores-V1.pdf
[U4]: https://ugpp.gov.co/sites/default/files/Parafiscales/abc_empleadores.pdf

## Rebanadas

**Partir sin un freno es peligroso:** si la ausencia se guarda y el motor no la lee, la quincena paga los 30 días y
además deja constancia de que la persona no trabajó. Por eso la primera entrega trae el freno.

- **R1, sin contador: registro y días.** CRUD, preview con días, `absences[]`, solapes, prórroga y bloqueos. Un
  empleado con una ausencia que toca el mes hasta esa quincena queda **bloqueado** con el motivo nuevo
  `AbsenceNotSupported`: liquidar responde el `payroll.liquidation.blocked` de hoy. `confirmNoAbsences` se sigue
  exigiendo. Motor y versión no cambian.
- **R2: valor y bases.** Cada tipo se abre por separado cuando el owner acepte la respuesta a sus preguntas (ver «Qué
  tipos se pueden abrir»); una lista en el dominio dice cuáles liquida el motor y los demás siguen bloqueados. Al
  abrir el primero, `confirmNoAbsences` deja de exigirse (D-8). Un tipo bloqueado nunca se liquida mal: no se liquida.

En R1 **un solo registro frena la nómina de toda la empresa**. No es peor que hoy, porque con esa ausencia la
confirmación sería falsa, pero sí más visible. Ver D-10.

## Modelo

`Absence`, agregado en `payroll`, por empleado y empresa, fuera de cualquier quincena (como `Vacation`):

| Campo | Tipo | Nota |
|---|---|---|
| `Id`, `TenantId`, `CompanyId`, `EmployeeId` | | Con dos empleadoras se registra en cada una |
| `Type` | `AbsenceType` | `GeneralIllness`, `WorkAccident`, `Maternity`, `Paternity`, `PaidLeave`, `UnpaidLeave` |
| `StartDate`, `EndDate` | `DateOnly` | Inclusive, 366 días como máximo (límite de vacaciones) |
| `ExtensionOf` | `AbsenceId?` | La ausencia inmediatamente anterior de la cadena |
| `PreviousMonthIbc` | `decimal?` | D-13 |
| `Notes` | `string?` | ≤ 500; D-15 |
| `Version`, `CreatedAt`, `UpdatedAt` | | `Version` es el token de concurrencia |

### Migración `AddAbsences` (R1)

Sólo agrega `payroll.absences`: `CHECK` de `type` y de fechas, índice `(tenant_id, company_id, employee_id,
start_date)`, FK real a `companies.companies` (`RESTRICT`), FK a sí misma en `extension_of` (`RESTRICT`), índice único
parcial en `extension_of` (una cadena no se bifurca) y `EX_absences_no_overlap` con `btree_gist`. `PayrollUnitOfWork`
traduce la exclusión a 409 `payroll.absence.overlap` y el índice y la FK de `extension_of` a 422
`payroll.absence.extension_invalid`, por nombre. La FK `RESTRICT` responde `23001`, no `23503`.

### Migración de R2

- `employee_results.absence_days integer NOT NULL DEFAULT 0`.
- `company_settings.complete_general_illness boolean NOT NULL DEFAULT false` (D-18). **[inv.]** No va en la primera
  entrega de R2: espera a C-2.
- En Hr, dos claves legales nuevas (los dos porcentajes del CST 227): `GeneralIllnessFirst90DaysRate` y
  `GeneralIllnessAfter90DaysRate`. Ahí y no en el código, porque ningún porcentaje legal vive en el motor. `value` es
  `numeric(18,6)`. **[inv.]** Se propone `0,6667`, no `0,666667` (C-1). **La migración sólo amplía el `CHECK` de `key`: no
  siembra las filas** (R-1, ver «Revisión de R2»).

**Ninguna borra ni pisa datos** y las tres son aditivas. El `Down` de EF quita lo que agregó el `Up`, y con ello las
ausencias registradas: no se corre en producción.

## Días

**[inv.] Cambia la regla de días (D-19).** Antes copiaba `VacationCalendar.PayrollDays`: el 31 no sumaba y la diferencia
de febrero se le cargaba a la ausencia. MinSalud ([M2]) dice que la novedad se reporta con sus fechas reales y que una
incapacidad laboral sólo del 31 son 1 día de IRL y 29 trabajados; Aleluya liquida días calendario ([A14]). Con la regla
vieja, del 25 al 28 de febrero se pagarían 6 días de incapacidad y sólo hay 4. Regla propuesta, por quincena:

1. Días de ausencia = días **calendario**, sin pasar de `días que cubre el contrato − vacaciones`.
2. Si ausencias y vacaciones cubren todos los días calendario de la quincena que cubre el contrato, la diferencia
   también es ausencia: nadie cobra salario por una quincena en la que no trabajó ningún día.
3. Lo que se suma o se recorta va al último día de la última ausencia, con su pagador.

Días que cubre el contrato: 15 si cubre la quincena entera; si no, los reales hasta 15, como `WorkedDaysRule`. La cuenta
vive en un `AbsenceCalendar` puro que recibe contrato y vacaciones, y el DTO usa el mismo. Invariante: `trabajados +
vacaciones + ausencias = días que cubre el contrato`, y ninguno es negativo. *`VacationCalendar.PayrollDays` ya recibe el
contrato y cuenta sus días con la misma `ContractCoverage` (motor `2026.12.2`, rama `fix/payroll-dias-vacaciones-contrato`);
`AbsenceCalendar` recorta cada vacación a los días que el contrato cubre antes de contarla.*

**Lo que queda abierto:** del 16 al 31 da 15 y no 16, porque la primera quincena ya pagó 15 y el mes es de 30; MinSalud
no da ese ejemplo. Tampoco hay fuente para un febrero entero. Y una licencia **no** remunerada sólo del 31 descuenta un
día de salario.

**Ordinal (qué día de incapacidad es).** Cuenta días **calendario** desde el inicio de la cadena, también el 31,
porque la ley cuenta así los 2, 90 y 180. Sólo cuentan los días con incapacidad, no los de la interrupción (C-3).

| Caso | Días de ausencia | Regla anterior |
|---|---|---|
| 10 al 20 de noviembre | 6 y 5 | 6 y 5 |
| 25 de enero al 5 de febrero | 7 y 5 | 6 y 5 |
| Sólo el 31 de diciembre | 1 (14 trabajados) | 0 |
| 16 al 31 de diciembre | 15 (tope; 16 calendario) | 15 |
| 25 al 28 de febrero de 2027 | 4 (11 de salario) | 6 |
| 16 al 28 de febrero de 2027 | 15 (quincena entera; 13 calendario) | 15 |
| Ingreso el 20 de febrero de 2027, ausencia hasta el 28 | 9 de 9 | 9 de 9 |

**Prórroga** (`extensionOf`). Sólo `GeneralIllness` y `WorkAccident`; mismo tipo, empleado y empresa; empieza después
del fin de la anterior, con 30 días calendario de interrupción como máximo, y la anterior no tiene otra prórroga. Si
no, 422 `payroll.absence.extension_invalid`. Editar una ausencia de forma que rompa la cadena, o borrar una que tiene
prórroga, da lo mismo. QEP no valida diagnósticos ni los pide: «misma enfermedad» lo afirma quien registra.

## Validaciones

- **Contrato:** el vigente el día de inicio cubre también el fin; si no, 422 `payroll.absence.outside_contract`. Si Hr
  acorta el contrato después, el empleado queda bloqueado con `AbsenceOutsideContract`. Una licencia que cruza dos
  contratos se registra en dos partes.
- **Solape con otra ausencia:** 409 `payroll.absence.overlap`. La ley trata dos incapacidades simultáneas como una
  sola.
- **Solape con vacaciones:** al guardar la ausencia, 409 `payroll.absence.overlap`; al guardar vacaciones sobre una
  ausencia, 409 `payroll.vacation.overlap`. El `EXCLUDE` no cubre dos tablas, así que dos guardados simultáneos, o un
  pod viejo, pueden dejar el cruce: el planificador lo detecta y bloquea al empleado con `AbsenceOverlapsVacation`.
  Ver D-11.
- **Antes de la primera quincena de QEP:** se permite, porque una incapacidad que empezó en Siigo hace falta para
  contar sus prórrogas. No mueve ninguna quincena.
- **Futuras:** se permiten. **Empresa inactiva:** 422 `payroll.company.inactive`.

## Períodos

Una ausencia **alcanza** cada quincena con días suyos y la segunda de un mes cuya primera tiene días (el IBC es
mensual, igual que `VacationReach`). En una cadena, cambiar un eslabón alcanza también las quincenas de los
posteriores: cambia su ordinal.

| Estado de la quincena alcanzada | Al crear, editar o borrar |
|---|---|
| No existe o Borrador | Nada: se lee al liquidar |
| Liquidado o Reabierto | `MarkOutdated`: **hay que volver a liquidar** para aprobar |
| Aprobado o Cerrado | 422 `payroll.period.not_editable` si cambia lo que esa quincena lee |

**El bloqueo compara lo que la quincena lee, no la huella.** Se arma la proyección de las ausencias del empleado
recortada a `[1.º del mes, fin de la quincena]` (tipo, fechas, ordinal, IBC tecleado) antes y después; si es distinta,
se rechaza. Pasan así una prórroga posterior, alargar el fin más allá de una quincena aprobada y editar sólo `notes`.
No sirve la huella porque un empleado bloqueado no tiene huella y `WouldChangeAsync` lo lee como «no cambia»: en R1
dejaría pasar todo sobre lo aprobado.

- **Registro retroactivo sobre Aprobado o Cerrado:** se reabre (si cae en la primera, también la segunda del mes), se
  registra y se vuelve a liquidar. No hay ajuste automático en la quincena siguiente (D-12).
- **Sólo `notes`:** sube la versión de la ausencia y no desactualiza nada.
- **Volver a liquidar** usa la foto legal del período. Una foto de antes de R2 no trae los porcentajes:
  `LegalValueSet` los gana al final y anulables, y si el período tiene una ausencia que los necesita se resuelven a la
  fecha de **esa** foto. Nada de lo que la foto ya tenía cambia.

### Huella, instantáneas y versión

- `EngineInput` gana `IReadOnlyList<AbsenceInput> Absences` al final. `InputFingerprint.Of` quita `absences` cuando
  está vacía, como ya hace con `vacations`: sin ausencias, **ninguna huella cambia**, y los literales de
  `InputFingerprintTests` pasan sin editarse. «Completar al 100 %» viaja en cada `AbsenceInput`, no en
  `EngineSettings`: cambiarlo sólo afecta a quien tiene incapacidad.
- `notes` **no entra** en `EngineInput`, huella, resultado ni rastro.
- Aprobados y Cerrados se leen de su foto. `absencePay` y `absenceDays` ausentes en un JSON viejo se leen como 0.
- R1 no toca reglas de ausencias: la versión de este spec era `2026.12.1`; hoy el motor está en `2026.12.2` por la cuenta de
  los días de vacaciones sobre el contrato (rama `fix/payroll-dias-vacaciones-contrato`). Cada apertura de tipo en R2 la
  sube (R-26). La versión no entra en la huella, así que no desactualiza a nadie.
- En R1, un Liquidado que gana una ausencia queda `outdated`, y su empleado bloqueado cambia además la huella del
  conjunto (`sourceChanged`): por los dos lados no se aprueba.

## Cálculo (R2, propuesta a validar)

Cada quincena paga sus propios días; no hay anticipo, a diferencia de las vacaciones.

| Tipo | Valor por día de ausencia | IBC salud y pensión | ARL | Caja, ICBF, SENA |
|---|---|---|---|---|
| `GeneralIllness` | Días 1-90: 66,67 % de la base ÷ 30, también los días 1-2; 91-180: la mitad; piso SMMLV ÷ 30. Desde el 181, bloqueado (D-14) | El valor de la ausencia, piso SMMLV ÷ 30 | No | No |
| + completar al 100 % (aplazado, D-18) | La diferencia hasta salario ÷ 30, en línea aparte | Incluye el complemento (C-2, dudoso) | No (C-2, dudoso) | No (C-2, dudoso) |
| `WorkAccident` | 100 % de la base ÷ 30, desde el día siguiente al accidente | El valor; la parte del empleador la asume la ARL: la empresa la paga y la cobra (C-6) | No | No |
| `Maternity`, `Paternity` | 100 % del **salario al iniciar** ÷ 30; si varió, promedio del último año (C-7) | El valor | No | No (C-7: la UGPP se contradice) |
| `PaidLeave` | Salario vigente **cada día** ÷ 30 | IBC anterior ÷ 30 | **No** (C-4) | Sí, sobre lo pagado |
| `UnpaidLeave` | 0 | Sólo empleador, IBC anterior ÷ 30; trabajador 0 (C-5: la pensión es dudosa) | No | No |

**[inv.] Qué cambió y por qué:** 66,67 % en vez de 2/3 (es lo que usan MinSalud, la Corte y Aleluya, y nunca da menos
que 2/3); ARL de `PaidLeave` en «No» (UGPP); base de `Maternity` y `Paternity` en el salario al iniciar y no en el IBC
anterior (CST 236 y D. 780 art. 2.2.3.2.18); el día 181 se bloquea; el complemento se aplaza.

- **Base de `GeneralIllness` y `WorkAccident`:** IBC del mes anterior al inicio de la cadena: el de QEP si las dos
  quincenas de ese mes tienen resultado; si no, `previousMonthIbc`; si no, el salario del día anterior, con nota. Es
  el orden de las vacaciones (`VacationInputBuilder.PreviousIbcAsync`). **[inv.]** Si el mes anterior fue parcial, se
  divide por los días cotizados y no por 30 (Buk): 1.500.000 de 15 días son 100.000 diarios. El plan verifica qué hace
  hoy ese método.
- **[inv.] Base de `Maternity` y `Paternity`:** salario vigente el día uno. Si hubo salario variable es el promedio del
  último año, que QEP no puede calcular sin historia: ver D-13.
- **Cambio de salario en medio:** mueve sólo `PaidLeave` (por tramos, como `SalaryRule`) y el complemento al 100 %. La
  base de las incapacidades queda fija por la cadena, y la de maternidad y paternidad, por el día uno.
- **Salario, auxilio y recurrentes proporcionales:** `días trabajados = cubiertos − vacaciones − ausencias`. Ningún
  tipo causa auxilio. Los recurrentes fijos siguen igual. `WorkedDays` y `MonthAccumulators.WorkedDays` van sin
  ausencias.
- **Redondeo:** `máximo(0; redondeo(valor del mes hasta la quincena) − lo que la primera pagó)`, para que el mes cierre
  exacto aunque la base cambie entre las dos (R-2).
- **Tope de la base:** la base por día no pasa de 25 SMMLV ÷ 30 en las tres fuentes (R-3 y A-3): la tecleada y la del
  salario, con 30 días; la de QEP, con los días cotizados del mes parcial. Con 50.000.000 e ingreso el 8 de octubre,
  1.459.087,5 por día y no 1.666.667.
- **IBC del mes:** lo trabajado (con la regla del 40 %, sin las ausencias dentro) más la parte de vacaciones y la de
  ausencias, con piso por días y tope de 25 SMMLV. `UnpaidLeave` obliga a separar la base del trabajador de la del
  empleador. El rastro de `ibc` muestra cada parte. **[inv.]** El total del 40 % suma
  las licencias remuneradas, no las incapacidades ni las vacaciones (UGPP 153911/2024 y cartilla V4, C-4).
- **Horas extras y exoneración:** siguen con el salario mensual vigente. **FSP:** sobre el IBC del mes, como hoy.
- **Quincena sin ningún devengo:** las líneas de ley del trabajador se topan como con vacaciones
  (`CapWithoutEarnings`). Una deducción recurrente fija puede dar neto negativo y bloquear la aprobación, como hoy.
- **Provisiones:** las ausencias cuentan como tiempo de servicio, salvo `UnpaidLeave`. **[inv.]** Entran a salario
  vigente ÷ 30, como el `serviceValue` de vacaciones en `ProvisionsRule`, nunca por el valor del auxilio de
  incapacidad. La prima de `UnpaidLeave` es C-8. El auxilio de transporte de esos días no entra.
- **Líneas:** `absence:{id}`, y `absence_complement:{id}` para el complemento, grupo `Earning`, con rastro (fechas,
  ordinal, días por pagador, base y fuente, norma). `salaryConstitutive: null`. `PayrollSummary.AbsencePay` las suma y
  entra en devengado y neto.

**Ejemplo ficticio.** Salario e IBC anterior 3.000.000, mes completo, incapacidad común del 6 al 15: 10 días. Salario
2.000.000; días 1-2 (empleador) 133.340 y 3-10 (EPS) 533.360: ausencia 666.700; IBC 2.666.700; salud y pensión del
trabajador 106.668 cada una. *Con 2/3 exactos daba 666.667 y 106.667.* Con «completar al 100 %», cuando exista, 333.300
más en su línea.

## Liquidar y `confirmNoAbsences`

| | R1 | R2 |
|---|---|---|
| Se exige | Sí, como hoy | No: ausente, `null`, `true` o `false` pasan, y sin cuerpo también |
| Historial `absencesConfirmed` | `true` | `true` si llegó `true`; si no, `null` (la columna ya es anulable) |
| Auditoría | Como hoy | `absencesConfirmed` sólo si llegó `true` |

- **Pantalla vieja con R2:** manda `true` y sigue funcionando. Su texto dice que no hay ausencias fuera de las
  vacaciones; sólo es falso si alguien las registró con la pantalla nueva o por la API.
- **Pantalla nueva:** muestra el resumen sin casilla, pero **sigue mandando `true`** hasta que R2 esté desplegado sin
  pods viejos; si no, un pod viejo responde 422 `payroll.liquidation.absences_unconfirmed`. Ese código se conserva en
  el catálogo.

## Contrato HTTP

Grupo `/api/v1/tenants/{tenantId}/payroll`, base `/companies/{companyId}/employees/{employeeId}/absences`. Leer:
`payroll.period.read`. Escribir y previsualizar: `payroll.period.read` + `payroll.period.manage`. Sin permisos nuevos.

| Ruta | Respuesta |
|---|---|
| `GET …/absences` | 200, lista, del inicio más reciente al más viejo |
| `POST …/absences` | 201, la lista entera |
| `PUT …/absences/{absenceId}` | 200, la lista entera; `If-Match` (428 sin él, 412 vieja) |
| `DELETE …/absences/{absenceId}` | 200, la lista entera; `If-Match` |
| `POST …/absences/preview` | 200; no escribe, no mira solapes ni bloqueos (como vacaciones) |

**Cuerpo** (`POST`, `PUT` y preview; `notes` se ignora en preview):

```json
{ "type": "GeneralIllness", "startDate": "2026-12-06", "endDate": "2026-12-15", "extensionOf": null,
  "previousMonthIbc": null, "notes": null }
```

El `PUT` reemplaza todo: `notes` nulo o vacío la borra. Es un recurso nuevo, sin clientes viejos que proteger.

**`AbsenceDto`:**

```
{ id, employeeId, type, startDate, endDate, extensionOf, previousMonthIbc, notes,
  quincenas: [{ startDate, endDate, days }],  // días de nómina; la pantalla no los cuenta
  paidBy: [{ payer, days }],                  // Employer | Eps | Arl (y PensionFund, D-14); [] en UnpaidLeave
  version, can: { update, delete } }          // falso si alcanza una quincena Aprobada o Cerrada
```

`paidBy` suma los días de nómina de toda la ausencia: es el mínimo que deja a la pantalla decir «2 la empresa, 8 la
EPS». `can` es conservador, como en vacaciones; el handler puede aceptar algo más.

**Preview:** `{ quincenas, paidBy, firstDayNumber, estimatedAmount, base }`. `firstDayNumber` es el ordinal del primer día
en la cadena; `estimatedAmount` es `null` en R1 y mientras el tipo no esté abierto; después, lo que pagarían las
quincenas hoy. `base` es `{ ibc, days, source }` (ya capada con el tope de 25 SMMLV) o `null`: ver
[`2026-12-13-absence-preview-base-design.md`](2026-12-13-absence-preview-base-design.md).

**Cambios en DTO de hoy:** `PayrollEmployeeDetailDto.absences: AbsenceDto[]` (las que tocan la quincena) y
`PayrollPeriodDetailDto.absences: [{ employeeId, fullName, type, startDate, endDate, days }]`. En R2, además, la fila
del empleado gana `absenceDays: int?`, `PayrollTotalsDto` gana `absencePay` y la configuración,
`completeGeneralIllness` (con D-18, aplazada); su `PUT` sin el campo conserva lo guardado.

| Código | HTTP | Cuándo |
|---|---|---|
| `payroll.absence.not_found` | 404 | No existe en esa empresa y empleado del tenant |
| `payroll.absence.overlap` | 409 | Se cruza con otra ausencia o con vacaciones |
| `payroll.absence.outside_contract` | 422 | El contrato del inicio no cubre el rango |
| `payroll.absence.extension_invalid` | 422 | Reglas de la prórroga |
| `validation.failed` + `errors` | 422 | Tipo desconocido, fechas, más de 366 días, IBC ≤ 0, `notes` de más de 500 o con `\u0000` |
| Reutilizados | | `payroll.period.not_editable`, `payroll.employee.not_liquidable`, `payroll.company.inactive`, `payroll.company.not_found`, `payroll.employee.not_found` |

`BlockerReason` nuevos: `AbsenceNotSupported`, `AbsenceOutsideContract`, `AbsenceOverlapsVacation`, con su etiqueta en
`PayrollLabels`.

## Aislamiento, auditoría y datos de salud

- **Doble capa:** política en la ruta y `PayrollAuthorization.EnsureAsync` en el handler antes de leer. Otro tenant o
  sin permiso: **403, nunca 404**. Todo método de `IAbsenceRepository` recibe `tenantId`; la empresa y el empleado de
  la ruta tienen que ser los de la ausencia y los de `extensionOf`.
- **Auditoría:** `payroll.absence.created`, `.updated`, `.deleted`, recurso `absence`, por outbox en la misma
  transacción. Sólo **nombres** de campos, nunca valores: ni `type` ni el texto de `notes`.
- **Ley 1581:** el `type` ya es dato sensible (salud, maternidad) y `notes` puede traer un diagnóstico. Las dos las ve
  sólo quien tiene `payroll.period.read`, un permiso que hoy no entra en ningún rol de fábrica que no sea
  administrador. `notes` viaja únicamente en `AbsenceDto`: no va en el detalle del período, el rastro, el Excel,
  `period_events`, los logs ni los mensajes de error. El Excel lleva totales sin tipo (D-16). La pantalla advierte:
  «No escribas diagnósticos».
- **Sin adjuntos:** el PDF de la incapacidad no entra en este spec.

## Excel

La plantilla y la **importación** de novedades no cambian: son por quincena y concepto, y una ausencia es por rango.
El «Resumen de nómina» gana dos columnas en R2 (D-16). Los ocasionales no cambian de tratamiento.

## Rama hermana `feature/payroll-frecuencia-nota`: ya está en `develop` (`336cc3872`)

Revisado con `git diff 1e4dd4c84..336cc3872`. El hallazgo se mantiene, ahora como hecho y no como previsión:

- **No tocó `RecurringConceptRule`, el motor ni `InputFingerprint`:** filtra en `EngineInputFactory.RecurringOf`, que
  ahora recibe `period.Half`. `PayrollEngine.Version` sigue en `2026.12.1`. Acá sí se toca esa regla, sólo en los
  días.
- **Archivos en común:** los seis previstos (`EngineInputFactory.cs`, `PayrollDbContext.cs`,
  `PayrollDbContextModelSnapshot.cs`, `PayrollLabels.cs`, `PayrollDtos.cs`, `PeriodComposer.cs`) y dos que faltaban:
  `PayrollUnitOfWork.cs` (412 cuando chocan dos primeras notas) y `PayrollPeriod.cs` (notas; R2 toca
  `RecordLiquidation`). Todavía no hay código de ausencias, así que no hay conflicto que resolver: se parte de ahí.
- **La nota quedó en `EmployeeInputsDto.Notes`,** tabla `period_notes`, y guardar sólo la nota no desactualiza. Es el
  mismo criterio que `notes` de la ausencia, salvo que allá `null` conserva y acá borra, porque el `PUT` de acá es
  nuevo.
- **Semántica:** un proporcional `SecondHalf` se mide sobre los días de la segunda (su D-5); una ausencia esa quincena
  le baja todo el valor del mes. Es consecuencia de las dos reglas, no un defecto. Su nota es por quincena y la de acá
  por ausencia: no se mezclan.
- **Orden:** esta rama trae `develop` **antes de escribir código**, y `AddAbsences` se genera sobre el snapshot que ya
  incluye `20261203112627_AddRecurringFrequencyAndPeriodNotes`. No hay migración previa que borrar.

## Despliegue, pods viejos y vuelta atrás

Hoy hay una réplica con `RollingUpdate` y `maxSurge: 1`: dos versiones conviven un momento.

| Pod viejo (o vuelta atrás) con ausencias guardadas | Efecto |
|---|---|
| Liquida | **Paga los días completos sin avisar.** El pod nuevo lo ve `sourceChanged` y no deja aprobar; el viejo **sí** aprueba |
| Vuelve a liquidar un resultado de R2 | No escribe `absence_days`: queda el número viejo hasta volver a liquidar con el nuevo |
| Guarda vacaciones encima de una ausencia | Las acepta; el nuevo bloquea con `AbsenceOverlapsVacation` |
| Guarda la configuración | No nombra la columna nueva: se conserva |

**Regla operativa:** durante el rollout, y siempre que se vuelva atrás con ausencias registradas, **no se liquida ni
se aprueba nómina**. No se corre el `Down`. **Orden:** 1) backend R1, hasta que no queden pods viejos; 2) pantalla de
ausencias; 3) backend R2, por tipos; 4) la pantalla deja de mandar `confirmNoAbsences`.

**Orden de R2 (R-1):** 1) desplegar y esperar el rollout completo, sin pods viejos; 2) el operador carga en la consola
`GeneralIllnessFirst90DaysRate` = 0,6667 y `GeneralIllnessAfter90DaysRate` = 0,5, vigentes desde 2025-01-01. Mientras no
estén, liquidar con una `GeneralIllness` responde 422 `payroll.legal_parameter.missing` y la previsualización no estima;
`WorkAccident`, `PaidLeave` y las empresas sin ausencias se liquidan igual.

**Límite de la carga (A-1, R3):** la consola rechaza con 409 `hr.legal_parameter.in_use` una vigencia que alcance una
quincena ya calculada de **cualquier** empresa (spec 2026-11-22, «Uso»), salvo que la clave no tenga ninguna fila: ninguna
nómina pudo leerla. Así, la primera carga con 2025-01-01 entra aunque haya quincenas calculadas; una segunda fila de la
misma clave ya sigue la regla. Antes de A-1 sólo entraba una vigencia posterior a la última quincena calculada.

**Vuelta atrás una vez cargados los dos valores:** no se vuelve a una versión anterior a R2. Un pod viejo lee toda la
tabla, no conoce las claves y responde 500 en lo que use valores legales; el `Down` falla al volver al `CHECK` angosto en
vez de perder las filas; y la consola no deja borrar la última fila de una clave (`last_row`). Antes de cargarlos, la
vuelta atrás es la de siempre.

## Revisión de R2: R-1 a R-6

Las aprobó el owner el 2026-12-03, por chat, literal: **«Aprobado»** (copiado en la tarjeta zhlQpwV5).

| | Qué se decidió | Cómo quedó |
|---|---|---|
| **R-1** | La migración no siembra los dos porcentajes: un pod viejo lee toda la tabla con los nombres del enum y responde 500 | `AddGeneralIllnessRates` sólo amplía el `CHECK`. Los carga el operador: ver «Despliegue» |
| **R-2** | La segunda quincena ajusta lo que la primera pagó si la base cambió entre las dos, y el mes cierra | `MonthAccumulators.Absences` guarda por ausencia lo pagado y su parte del IBC: al final, opcional y fuera de la huella si está vacío |
| **R-3** | La base tecleada o del salario se topa en 25 SMMLV | Con la foto legal de la quincena, al liquidar y al previsualizar |
| **R-4** | `WorkAccident` no gana piso de SMMLV | Sin cambio. **Se consulta con el contador** si el subsidio por accidente tiene piso cuando la base por día queda bajo SMMLV ÷ 30 |
| **R-5** | Se conserva (a), la ausencia de un contrato anterior, y se suma (b): días de ausencia en una primera quincena liquidada sin el empleado | `AbsenceNotSupported` en los dos casos, sin código nuevo. Con la primera en Borrador no se muestra: la segunda ya espera por `payroll.period.first_half_not_liquidated` |
| **R-6** | Se queda como está | Sin cambio |

**R-2, lo más simple que cierra el mes** cuando el ajuste no cabe:

- **El pago de una ausencia nunca es negativo.** Si la primera pagó más de lo que hoy vale el mes, la segunda paga 0 y el mes y el IBC se
  quedan en lo pagado.
- **Los aportes de la segunda sí pueden salir negativos con `PaidLeave`** si el IBC anterior baja mucho entre las dos: es la
  devolución dentro del mes y el total cierra. Licencia de todo noviembre, salario 3.000.000 e IBC anterior corregido de
  8.000.000 a 3.000.000: salud 160.000 y −40.000. **Se deja así (A-2, owner 2026-12-03)** y se consulta con el contador.
- **Una ausencia que termina en la primera quincena no se ajusta:** no tiene línea en la segunda. El IBC lleva lo que se
  pagó.
- **`PaidLeave` se paga a salario:** si cambió el salario, se ajusta igual; si cambió el IBC anterior, sólo cambia su parte
  del IBC, sobre todos sus días del mes si sigue en la segunda.
- Un resultado guardado sin el campo se lee igual, y la primera quincena se recalcula con la base de hoy.

**Día 181 que cae en un 31:** la liquidación ya bloqueaba y la previsualización daba un valor. Ahora las dos usan el último
día calendario (`AbsenceSupport.IsLiquidatedUpTo`): bloqueado y sin estimado.

## R3: decisiones A-1 a A-7 (aprobado por el owner 2026-12-03)

Tarjeta <https://trello.com/c/M64rX2hG>. El owner respondió **«Aprobado»** a las recomendaciones. Verificado sobre `develop`
`99e3fcffa`.

| | Decisión | Contrato que se construye |
|---|---|---|
| **A-1** | Una clave legal sin filas queda fuera de la regla de uso | `LegalParameterWriter` (formulario y carga por Excel) y `LegalParameterImportAnalyzer` (vista previa del Excel) no aplican `hr.legal_parameter.in_use` a una clave, escalar o de tramos, que **no tenía ninguna fila antes del lote**: ninguna nómina pudo leerla. Una clave con filas sigue igual (409 con conteos). `last_row`, validaciones y auditoría, sin cambio. Cambia la regla «Uso» del spec 2026-11-22 sólo en ese caso |
| **A-2** | El aporte negativo de `PaidLeave` en la segunda quincena se queda | Sin código. Queda documentado en «Revisión de R2» y se consulta con el contador |
| **A-3** | La base por día de una ausencia nunca supera 25 SMMLV ÷ 30, en las tres fuentes | `AbsenceBase.CappedBy`: `ibc = mínimo(ibc; IbcCapSmmlv × Smmlv × días cotizados ÷ 30)`, con la foto legal de la quincena, al liquidar y al previsualizar. Tecleada y salario van con 30 días (igual que R-3); la de QEP, con los días cotizados del mes parcial. Ejemplo: salario 50.000.000, ingreso el 8 de octubre (23 días, IBC 38.333.333): base 33.559.012,5, **1.459.087,5 por día**, no 1.666.667 |
| **A-4** | Sin piso del mínimo en `WorkAccident` | Sin cambio hasta que responda el contador |
| **A-5** | No se borra un empleado que tiene ausencias | `DELETE /api/v1/tenants/{tenantId}/hr/employees/{employeeId}` responde **422 `hr.employee.not_deletable`** (el código que ya usa el borrado, sin código nuevo) si el empleado tiene alguna ausencia en cualquier empresa del tenant, y `EmployeeDetailDto.canDelete` sale `false`. Hr no referencia a Payroll: puerto `IEmployeeAbsences` en Hr y `IPayrollEmployeeAbsences` en Payroll, con el adaptador en el Bootstrapper, como `IFrozenPayrollPeriods` |
| **A-6** | Campo opcional en `POST …/absences/preview` para saber qué ausencia se edita | `absenceId: Guid?` en el cuerpo, nulo al crear (sin cambio). Con valor, el preview quita esa ausencia guardada del conjunto del empleado y pone la candidata con ese mismo id, así la cadena de prórrogas (`extensionOf`) y el ordinal no se rompen y sus días no se cuentan dos veces. Si el id no existe en esa empresa, ese empleado y ese tenant: **404 `payroll.absence.not_found`** (el código que ya usan PUT y DELETE). Rutas, permisos, forma de la respuesta y migraciones, sin cambio |
| **A-7** | La auditoría sigue sin `type` ni `notes` | Sin cambio: son datos de salud |

**Versión del motor:** sigue en `2026.12.3`. A-3 cambia la entrada (`AbsenceInput.PreviousMonthIbc`), no una regla del motor,
igual que R-3. Ningún caso de oro cambia. La huella sí cambia para quien tenga la base topada (sueldo de más de 25 SMMLV con el
mes anterior parcial en QEP): su quincena Liquidada queda por volver a liquidar.

**A-6 (aprobado por el owner 2026-12-03, «Aprobado» sobre la opción recomendada):** `absenceId` en el cuerpo del preview, como describe la fila. Se descartó `excludeAbsenceId` (como `excludeProductId` y `excludeCustomerId`) porque la candidata ocupa el lugar de la ausencia y no sólo se excluye la guardada.

## Decisiones que toma el owner

| | Pregunta | Recomendación y motivo |
|---|---|---|
| **D-10** | ¿Se parte en R1 y R2? | **Sí, con el freno.** R1 se construye y va a `develop` ya; a producción, junto con el primer tipo de R2, porque sola sólo sirve para registrar y un registro frena la nómina de la empresa. Alternativa: esperar al contador y sacar todo junto, sin avanzar la pantalla. **[inv.]** Sin cambio; el primer tipo de R2 ya tiene candidatos |
| **D-11** | ¿Incapacidad durante vacaciones? | **Rechazar (409)** y pedir que se recorten primero las vacaciones. Partirlas solas mueve un pago anticipado y su foto. Costo: si esa quincena está aprobada, hay que reabrirla. Alternativa: interrupción automática, en otro spec. **[inv.]** Se mantiene, con un matiz: el D. 780 art. 2.2.3.3.8 ordena interrumpir y reanudar al día siguiente. Recortar a mano cumple la norma si quien registra reprograma los días; la pantalla lo tiene que decir al recibir el 409, y la interrupción automática pasa a ser una deuda, no un extra |
| **D-12** | ¿Ausencia que llega tarde, con la quincena Aprobada o Cerrada? | **Reabrir, registrar y volver a liquidar.** El ajuste en la quincena siguiente mezcla meses en el IBC y en la PILA. Alternativa: línea de ajuste, en otro spec. **[inv.]** Sin cambio: Aleluya también edita el período cerrado; Buk ofrece la alternativa con su «fecha de aplicación» |
| **D-13** | ¿Campo opcional `previousMonthIbc`? (no está en la tarjeta) | **Sí, como en vacaciones.** Sin él, quien tuvo comisiones o extras antes de entrar a QEP se liquida sobre el salario. **[inv.]** Se mantiene: Aleluya también deja teclear la base. Pero este campo **no sirve** para el promedio del último año de maternidad y paternidad: falta decidir otro campo o un bloqueo antes de abrir esos tipos |
| **D-14** | ¿Incapacidad común desde el día 181? | **[inv.] Cambia: dejar bloqueado al empleado (`AbsenceNotSupported`), con `payer: PensionFund` para mostrarlo.** Antes era valor 0. Que el fondo paga está claro (Buk tampoco genera pago), pero la empresa sigue cotizando sobre el subsidio y no hay fuente firme de esa base en la nómina: un valor 0 dejaría esos días sin IBC. Costo: **frena la nómina de toda la empresa** cuando alguien llega al día 181. Alternativa: valor 0 y el IBC que fije el contador |
| **D-15** | ¿Quién lee `notes`? | **Quien tiene `payroll.period.read`**, igual que la nota de la rama hermana. Alternativa: sólo `payroll.period.manage` |
| **D-16** | ¿El «Resumen de nómina» suma «Días de ausencia» y «Ausencias»? | **Sí, sin tipo ni nota.** Sin ellas el devengado del Excel no cuadra por columnas. Las columnas pasan de 31 a 33 |
| **D-17** | ¿`SalaryAndPaidAbsences` suma las ausencias al tope del auxilio? | **No; dejarla como está.** El motor compara el salario mensual completo, que ya las incluye. Sumarlas le quitaría el auxilio a alguien de 3.000.000 (3.000.000 + 666.667 > 3.501.810) sólo por enfermarse |
| **D-18** | ¿Alcance de «completar al 100 %»? | **Sólo `GeneralIllness`, días 1 a 180, por empresa, apagado por defecto,** con `payroll.settings.manage`. El CST no lo exige y prenderlo solo subiría costos sin avisar. **[inv.] Cambia: se aplaza hasta que C-2 tenga respuesta;** no se encontró fuente sobre su naturaleza salarial. Aleluya y Buk permiten además 100 % sólo en los días 1-2: si el owner lo quiere, el interruptor pasa a ser una lista de opciones |
| **D-19** | **[inv.] Nueva.** ¿Cómo se cuentan el 31 y el final de febrero? | **Días calendario, con el tope y el cierre de quincena de «Días».** Sigue a MinSalud y a Aleluya. Alternativa: la regla de vacaciones (el 31 no cuenta), que sigue a Gerencie y deja los dos módulos iguales, pero en febrero paga días de incapacidad que nadie certificó |

## Preguntas y respuesta propuesta

Todas con datos ficticios, SMMLV 2026 de 1.750.905 y mes de 30 días. Las cifras de C-2 y C-10 usan ya el 66,67 %.

| | Pregunta | Abre |
|---|---|---|
| **C-1** | Salario 3.000.000, IBC del mes anterior 3.600.000, 10 días de incapacidad común. ¿Los días 1-2 van sobre el salario (133.333) o sobre ese IBC (160.000), y los días 3-10 sobre el IBC (640.000)? ¿Se usa 2/3 exacto (66.666,67 por cada 100.000) o 66,67 % (66.670)? Con salario mínimo, ¿los 10 días se pagan a 583.635, también los del empleador? | `GeneralIllness` |
| **C-2** | Mismo caso con IBC anterior de 3.000.000: incapacidad 666.700 y la empresa completa 333.300. ¿Ese complemento es salario? ¿El IBC del mes es 2.666.700 o 3.000.000, y el complemento entra en el 40 %, ARL, parafiscales y prestaciones? | Complemento |
| **C-3** | Incapacidad del 1 al 10, otra del 25 al 30 por lo mismo. ¿La segunda empieza en el día 11 (sin contar los 14 de pausa) y no tiene días a cargo del empleador? Con 3.000.000, ¿del 91 al 180 son 50.000 diarios subidos al piso de 58.363,50? ¿Desde el 181 la nómina paga 0 y qué aportes sigue haciendo la empresa? | `GeneralIllness` |
| **C-4** | Licencia remunerada de 3 días, salario 3.000.000, IBC anterior 3.300.000: se pagan 300.000. ¿La salud y pensión de esos días van sobre 330.000 o 300.000? ¿Se paga ARL? ¿Los 300.000 entran en caja, ICBF y SENA y en el total del 40 %? | `PaidLeave` |
| **C-5** | Licencia no remunerada de 5 días, IBC anterior 3.000.000 (500.000 por los 5 días). ¿La empresa paga salud 42.500 (0 si está exonerada)? ¿Pensión del empleador 60.000, y al trabajador 0 o 20.000? | `UnpaidLeave` |
| **C-6** | Accidente el lunes 7, incapacidad del 8 al 17, IBC 3.000.000. ¿El día 7 es salario normal y los 10 días van al 100 % (1.000.000)? ¿Qué IBC se usa si varía? ¿Los 120.000 de pensión del empleador los paga la empresa y los cobra, o no los registra? ¿Igual en enfermedad laboral? | `WorkAccident` |
| **C-7** | Maternidad de 126 días, IBC anterior 3.000.000, salario al iniciar 3.200.000. ¿Se pagan 12.600.000 o 13.440.000? ¿Hay caja, ICBF y SENA sobre ese valor? Paternidad, 14 días: ¿misma base? | `Maternity`, `Paternity` |
| **C-8** | Salario 3.000.000, 10 días de incapacidad. ¿Cesantías, prima y vacaciones del mes se provisionan sobre 3.000.000 o 2.000.000? ¿Y con 10 días de licencia no remunerada: se descuentan de cesantías y vacaciones, y también de la prima? | Todos |
| **C-9** | Incapacidad del 16 al 31 de diciembre: 16 días calendario, 100.000 diarios de base. ¿Se pagan 15 días (nómina de 30) o 16? ¿Y del 25 al 28 de febrero, 6 o 4? | Todos |
| **C-10** | La empresa paga en nómina lo de EPS y ARL (533.360 en el caso de C-2) y luego lo cobra. ¿Debe verse como costo de la empresa o como cuenta por cobrar en el «Costo empresa»? | Todos |

**[inv.] Respuesta propuesta.** Certeza: **norma clara**, **práctica mayoritaria** o **dudoso**. Es una propuesta para
el owner; si el contador dice otra cosa, la de él la reemplaza.

| | Respuesta propuesta | Certeza | Fuentes | Qué cambia en «Cálculo» |
|---|---|---|---|---|
| **C-1** | Todo sobre el IBC anterior al 66,67 %: 160.008 (días 1-2) + 640.032 = **800.040**. Con el mínimo, **583.635** por los 10 días, también los del empleador | Piso y base desde el día 3: norma clara. Base y porcentaje de los días 1-2, y 66,67 % en vez de 2/3: práctica mayoritaria | [M3] art. 2.2.3.3.1; [M1]; [A1]; [A3]. En contra, [G1]: el empleador liquida sobre el salario | 66,67 % en vez de 2/3. Si el IBC subió más de 40 % frente al promedio de 12 meses, la EPS no reconoce el exceso ([M3] art. 2.2.3.4.5) y queda a cargo de la empresa |
| **C-2** | IBC del mes **3.000.000** en salud y pensión (120.000 cada una al trabajador); sin ARL, parafiscales ni 40 %; las prestaciones ya van sobre el salario | **Dudoso:** ninguna fuente trata el complemento de frente; es inferencia | [A6] (IBC = valor pagado) y [B1] (IBC = pago del comprobante, complemento en línea aparte). Si es salario: **sin fuente** | El complemento sale de la primera entrega (D-18) |
| **C-3** | Sí: la segunda son los días 11 a 16, con **0** a cargo del empleador. Del 91 al 180, **58.363,50** diarios. Desde el 181 paga el fondo; los aportes de la empresa, sin cifra | Prórroga, 50 % y piso: norma clara. Desde el 181: pagador claro, aportes **dudosos** | [M3] art. 2.2.3.3.2; [M1]; [A7]; [B1]. Que se cotiza sobre el auxilio después del 180, sólo en extractos | Desde el 181 se bloquea (D-14) |
| **C-4** | Salud y pensión sobre **330.000**; ARL **no**; caja, ICBF y SENA sobre **300.000** (ICBF y SENA, 0 con exoneración); los 300.000 **sí** suman al total del 40 % | Salud, pensión y parafiscales: norma clara. ARL y 40 %: criterio de la UGPP y práctica mayoritaria | [M4] art. 3.2.5.1; [U1] (24-01-2024); [U2] (s. f.); [S2]. En su ejemplo la UGPP suma a salud y pensión el valor pagado, no el IBC anterior: manda el decreto | ARL pasa a «No» y la licencia entra en el total del 40 % |
| **C-5** | Salud del empleador **42.500** (0 si está exonerado), trabajador 0. Pensión del empleador **60.000**, trabajador 0 | Salud: norma clara. Pensión: **dudoso** | [M4] art. 3.2.5.2; [A12]; [M5] acepta 12 o 16 %. [U3] (s. f.) incluye pensión y [U2] no; con [S3] serían 80.000; con [G4], 0 si no se pacta | Nada; el tipo sigue cerrado |
| **C-6** | Día 7, salario normal; los 10 días, **1.000.000**; base, el último IBC pagado a la ARL antes del inicio. Trabajador: 40.000 de salud y 40.000 de pensión. Los **120.000** se registran, se pagan en la PILA y se cobran (igual los 85.000 de salud patronal, si no hay exoneración). Enfermedad laboral: igual, desde el día siguiente al diagnóstico | Pago, base y quién asume: norma clara. Registrar y cobrar: práctica, una sola fuente | [Ley 1562/2012 art. 5 par. 2](https://cancilleria.gov.co/sites/default/files/Normograma/docs/ley_1562_2012.htm); [M4] art. 3.2.1.10; [A1]; [G2]. En contra, [B1]: el primer día, a la empresa | La cuota patronal sale como aporte de la empresa y el recobro queda fuera de QEP. «Último IBC pagado» se toma como el del mes anterior, igual que Aleluya |
| **C-7** | Maternidad **13.440.000**; paternidad, 14 días, **1.493.333**. Sin caja (serían 537.600), SENA (268.800) ni ICBF (403.200) | Valor con salario fijo: norma clara. Parafiscales: práctica mayoritaria, con **la UGPP en contradicción** | CST 236; [M3] art. 2.2.3.2.18; [A8]; [A10]; [G3]. [U2] no la suma; [U4] (archivo de 25-08-2022) y MinProtección 2009, sí | La base deja de ser el IBC anterior. Con salario variable es el promedio de un año y QEP no tiene el dato. Si faltaron semanas en la gestación la EPS paga proporcional: quién asume la diferencia, **sin fuente** |
| **C-8** | Incapacidad: las tres sobre **3.000.000**. No remunerada: cesantías y vacaciones sobre **2.000.000** y prima sobre **3.000.000** | Incapacidad: práctica mayoritaria. Cesantías y vacaciones de la no remunerada: norma clara (CST 53). Su prima: **dudoso** | [T1] (MinTrabajo 43865/2023); MinTrabajo 55767/2023 (sólo extracto); [G5]; [A5]; [A12], que reconoce la discusión sobre la prima | Provisiones como el `serviceValue` de vacaciones |
| **C-9** | 16 al 31 de diciembre: **15** (1.500.000 de base; 1.000.050 al 66,67 %). 25 al 28 de febrero: **4** (266.680) | **Dudoso:** MinSalud contesta sólo el caso de un día 31; el resto es inferencia | [M2] (17-04-2026); [A14]; en contra, [G6] | La regla de «Días» entera (D-19), también los días que muestra R1 |
| **C-10** | Días 1-2, costo: **133.340**. Días 3-10, cuenta por cobrar: **533.360**, si hay certeza razonable de cobro (sin 4 semanas cotizadas la EPS no reconoce). El reintegro baja el gasto o la cuenta; no es ingreso | Contabilidad: doctrina del CTCP, clara. Cómo se ve en QEP: decisión del owner, no legal | [C2] (CTCP 0214/2025); [G7]; [M3] art. 2.2.3.3.1. Aleluya no documenta el asiento | Ninguna cifra. El rastro de la línea lleva el valor por pagador; separar lo recobrable en «Costo empresa» sería un campo nuevo, sin diseñar |

### Qué tipos se pueden abrir

| Tipo | ¿Certeza suficiente para que el owner lo abra sin más consulta? |
|---|---|
| `GeneralIllness`, días 1 a 180, sin complemento | **Sí** |
| `WorkAccident` | **Sí** |
| `PaidLeave` | **Sí** |
| `GeneralIllness` desde el día 181 y «completar al 100 %» | **No:** aportes (C-3) y naturaleza del complemento (C-2) |
| `Maternity`, `Paternity` | **No:** la UGPP se contradice en parafiscales y falta la base para salario variable (C-7) |
| `UnpaidLeave` | **No:** pensión (C-5) y prima (C-8) |

**Límite de los tres «Sí»:** C-9 es dudosa. Si el owner acepta D-19 asumiendo esa duda, se abren completos; si no, se
abren salvo las ausencias que tocan un 31 o el último día de febrero, que siguen bloqueadas.

**Contradicciones entre fuentes:**

- Aleluya consigo misma: días 1-2 al 66,67 o al 100 %, y días 91-180 al 50 o al 66,67 %. Se sigue a MinSalud.
- UGPP consigo misma: [U4] suma incapacidad y maternidad a los parafiscales y [U2] no; [U3] incluye la pensión en la
  suspensión y [U2] no. En incapacidad se sigue a [U2] y al Consejo de Estado; lo demás queda cerrado.
- Siigo, Aleluya y Gerencie en la pensión de la no remunerada: 16 %, 12 % o nada sin pacto.
- MinSalud y Gerencie en el día 31: se sigue a MinSalud.

**No se encontró:** la naturaleza del complemento al 100 %; los aportes exactos desde el día 181; quién asume la
maternidad proporcional; febrero entero en la PILA; en Aleluya, el cruce con vacaciones, la opción por defecto y el
asiento del recobro. Los «casos PILA» de MinSalud (5, 7, 9 y 10) respondieron 404.

## Pruebas (TDD, 3 bloques; RED antes que GREEN)

**Bloque 1 (R1): dominio, días y CRUD.**

- Unitarias de `AbsenceCalendar`: la tabla de días (D-19), 31, febrero de 28 y 29, ingreso el 20 de febrero, ingreso
  el 17 de enero, retiro a mitad, vacaciones y ausencia en la misma quincena; siempre se cumple el invariante.
- Cadena: interrupción de 30 y 31 días, otro tipo, bifurcación, edición que la rompe, borrado con prórroga. `paidBy`
  por tipo.
- Validadores: cada fila de la tabla de errores. Auditoría sin `type` ni texto.
- Integración: alta, edición, borrado, 412, 428, otro tenant 403, otra empresa 404, solapes en los dos sentidos,
  exclusión concurrente, `23001` de la prórroga, empleado excluido.

**Bloque 2 (R1): períodos y freno.**

- Con ausencia, `liquidate` da `payroll.liquidation.blocked`; sin ausencia, todo igual que hoy y los casos de oro no
  se tocan.
- Aprobado: crear dentro da `not_editable`; alargar hacia una quincena en Borrador pasa; editar `notes` pasa. Un
  eslabón viejo editado desactualiza las quincenas de su prórroga. Liquidado y Reabierto quedan `outdated`.
- Cruce con vacaciones insertado por SQL: bloquea. `absences[]` en los dos detalles, también para excluidos.

**Bloque 3 (R2, uno por tipo que se abra).**

- Casos de oro con las respuestas aceptadas, uno por pregunta del tipo que se abre: cruza quincenas, cruza mes,
  quincena entera ausente, salario mínimo, cambio de salario, días 90/91 y 180/181 (bloqueo), mes anterior parcial,
  mezcla con vacaciones, recurrente proporcional.
- `InputFingerprintTests`: los literales actuales pasan sin editarse; la foto legal vieja se completa sin cambiar el
  resto.
- `confirmNoAbsences` ausente, `true`, `false` y sin cuerpo. `PUT` de configuración sin el campo conserva.
- Resultado viejo sin `absencePay` se lee como 0. Columnas del Excel y cuadre del devengado.

El implementador corre unitarias e integración filtrada por nombre; el gate lo corre la sesión que cierra la rama.

## Archivos

- **Nuevos, R1:** `D/Absence.cs`, `AbsenceId.cs`, `AbsenceType.cs`, `AbsencePayer.cs`, `AbsenceCalendar.cs`,
  `AbsenceChain.cs`; `A/IAbsenceRepository.cs`, `AbsenceDtos.cs`, `AbsenceValidators.cs`, `AbsenceRules.cs`,
  `AbsenceReach.cs`, `AbsenceLocks.cs`, `AbsenceComposer.cs`, `SaveAbsence.cs`, `DeleteAbsence.cs`, `ListAbsences.cs`,
  `PreviewAbsence.cs`; `I/Persistence/AbsenceRepository.cs` y la migración.
- **Se tocan, R1:** `D/PayrollErrorCodes.cs`, `D/BlockerReason.cs`, `A/PayrollEligibility.cs`,
  `LiquidationPlanner.cs`, `PeriodComposer.cs`, `PayrollDtos.cs`, `PayrollLabels.cs`, `PayrollAuditActions.cs`,
  `PayrollNotFound.cs`, `SaveVacation.cs` (cruce), `I/Persistence/PayrollDbContext.cs`, `PayrollUnitOfWork.cs`,
  `PayrollInfrastructureExtensions.cs` y `Modules.Payroll.Api/PayrollEndpoints.cs`.
- **R2:** `D/Engine/AbsenceInput.cs`, `AbsenceDaysRule.cs` y `AbsencePayRule.cs` nuevos; `EngineInput`, `SalaryRule`,
  `TransportAllowanceRule`, `RecurringConceptRule`, `IbcRule`, `EmployeeDeductionsRule`, `SolidarityFundRule`,
  `EmployerContributionsRule`, `ProvisionsRule`, `PayrollEngine`, `PayrollSummary`, `LegalValueSet`, `LegalBasis`;
  `EngineInputFactory`, `InputFingerprint`, `LiquidatePeriod`, `PayrollPeriod.RecordLiquidation`,
  `PayrollColumnLayouts`, `ExportPeriod`, `EmployeeResultRow`, la configuración, `Bootstrapper/PayrollLegalValues.cs`
  y `LegalParameterKey` con sus etiquetas en Hr.

## Arquitectura

Sin módulos, puertos ni referencias nuevas entre proyectos: Hr sigue entrando por `IPayrollHrDirectory` e
`IPayrollLegalValues`. No se toca `tests/ArchitectureTests/` y no hay servicios hospedados, así que **no se espera**
ningún aviso «Requiere autorización del owner» de `test-feature.ps1` (no se corrió). El contrato HTTP sí cambia: por
eso este spec pide aprobación.

**Fuera de alcance:** suspensión, luto, ajustes retroactivos, recobro a EPS y ARL, PILA y nómina electrónica,
adjuntos, saldos y solicitudes del empleado.

**Clase:** R1 normal, dos bloques; R2 compleja.

Risk: alto en R2, también después de investigar, porque toca días, IBC, aportes y provisiones, y un error paga o
cotiza mal. Medio en R1: no cambia cifras, pero frena la liquidación. Los puntos delicados son un pod viejo o una
vuelta atrás con ausencias guardadas, el bloqueo sobre quincenas aprobadas, las cadenas de prórroga y los datos de
salud.

## Cierre de A-2 y A-4 sin el contador (2026-12-13)

Decisión del owner: las consultas al contador se cierran con las fuentes públicas
([spec](2026-12-13-payroll-work-accident-floor-design.md), tarjeta <https://trello.com/c/4nHtSCxZ>). **R-4 y A-4:** `WorkAccident` sí
tiene piso de SMMLV ÷ 30 por día (Ley 776/2002 art. 3 y Sentencia C-543 de 2007); motor `2026.12.5`. **A-2:** el aporte negativo de
`PaidLeave` en la segunda quincena se queda como está, sin consulta. Las menciones de «se consulta con el contador» de arriba quedan
reemplazadas por esto.
