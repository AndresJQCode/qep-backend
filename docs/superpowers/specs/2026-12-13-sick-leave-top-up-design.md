# Nómina: completar al 100 % los días 1 y 2 de la incapacidad común

Fecha: 2026-12-13. Tarjeta: <https://trello.com/c/yLNT6Kmz> («[backend] Nómina: completar al 100 % los días 1 y 2 de
incapacidad común»), rebanada 1 de 1. Rama: `feature/sick-leave-top-up`. Habilita la tarjeta del frontend
<https://trello.com/c/QS2HXbqQ>. Spec previo: `docs/superpowers/specs/2026-12-03-payroll-ausencias-design.md` (D-18, C-2,
«Huella, instantáneas y versión»). Plan cerrado: el implementador no decide contrato ni reglas; lo que queda a su criterio
está en la última sección.

## 1. Qué y por qué

Ajuste por empresa para completar al 100 % del salario los días 1 y 2 de una incapacidad común. Hoy QEP sólo paga el
auxilio legal (66,67 % de la base ÷ 30, con piso de SMMLV ÷ 30) y muchas empresas pagan el 100 % por política. Lo que la
empresa paga por encima del auxilio va en una línea aparte, con rastro, y la empresa lo prende o apaga en la configuración
de nómina.

Contrato aprobado por el owner (2026-12-13, en <https://trello.com/c/mWocNRmA>):

- **Rutas:** `GET|PUT /api/v1/tenants/{tenantId}/payroll/companies/{companyId}/settings`, permisos sin cambio (`GET`:
  `payroll.period.read` o `payroll.settings.manage`; `PUT`: `payroll.settings.manage`). Ya existe; cambia: suma
  `generalIllnessTopUp`.
- **Campos:** `generalIllnessTopUp: None | FirstTwoDays`, por defecto `None`, siempre presente en la respuesta. El `PUT`
  sin el campo (o con `null`) conserva lo guardado. Columna nueva en `payroll.company_settings` con `None` por defecto; la
  migración no borra nada.
- **Línea nueva** `absence_complement:{absenceId}`, grupo `Earning`, etiqueta genérica «Complemento de ausencia» (sin tipo:
  dato de salud), con rastro.
- **Errores:** `422 validation.failed` con `errors.generalIllnessTopUp` para un valor desconocido.
- **Reglas:** complemento = salario vigente ÷ 30 por día (días 1 y 2 de la cadena) menos lo legal ya pagado esos días; si
  lo legal es igual o mayor, 0. Cuenta en el IBC de salud y pensión; no en ARL, parafiscales ni el 40 % (inferencia: no hay
  norma que diga si es salario). Entra en el total de ausencias y en «Ausencias» del Excel. La previsualización
  (`estimatedAmount`) lo incluye. Una prórroga no repite los días 1 y 2.
- **Recalcular:** nada automático. Una quincena `Liquidated` con esos días queda desactualizada (`sourceChanged`) y toma el
  ajuste al volver a liquidar; una sin esos días no debe quedar marcada. `Approved` y `Closed` no cambian.
- **Lo que no cambia:** pago legal, valores legales, demás ausencias, las huellas de entrada cuando la opción está
  apagada.

Criterios de aceptación (copiados de la tarjeta):

- Con FirstTwoDays, salario 3.000.000, IBC anterior 3.000.000 y 10 días: la ausencia paga 666.700 y el complemento 66.660.
- Con None, la liquidación es idéntica a la de hoy.
- El PUT guarda el ajuste y el GET lo devuelve; sin el campo lo conserva.
- Cambiar el ajuste deja desactualizada una quincena liquidada con los días 1 o 2 y ninguna otra.
- Una prórroga no genera complemento.
- El complemento entra en salud y pensión y no en parafiscales.

Fuera de esta rebanada: completar al 100 % los demás días (aplazado).

Prototipo: no aplica (la tarjeta no lo trae).
Necesidad: https://trello.com/c/mWocNRmA
Evidencia: API

**Números verificados contra el código** (`AbsencePayRule.Illness`, tasa `0,6667`, SMMLV de prueba 1.750.905):

| Caso | Cuenta | Resultado |
|---|---|---|
| Ausencia, 10 días, IBC 3.000.000 | 3.000.000 × 0,6667 × 10 ÷ 30 = 666.700 (sobre el piso 583.635) | **666.700** |
| Legal de los días 1 y 2 | 3.000.000 × 0,6667 × 2 ÷ 30 = 133.340 | 133.340 |
| Salario de los días 1 y 2 | 3.000.000 × 2 ÷ 30 = 200.000 | 200.000 |
| Complemento | redondeo al peso(200.000 − 133.340) | **66.660** |

Cuadran con la tarjeta. Con 2/3 exactos daría 66.667: el 66,67 % de los valores legales es lo que hace salir 66.660.

## 2. Diseño

### Término

Término de la tarjeta, tal cual (no hay `docs/glosario.md` en el repo):

- **Complemento de incapacidad** (nuevo): lo que la empresa paga por encima del auxilio legal de incapacidad. Evitar: bono
  de incapacidad.

Nombres en código: el ajuste es el enum `GeneralIllnessTopUp` (`None`, `FirstTwoDays`) y el campo
`generalIllnessTopUp`; el cálculo es `AbsencePayRule.TopUp(...)`; la línea es `absence_complement:{absenceId}`
(`AbsencePayRule.TopUpCodePrefix`), con etiqueta «Complemento de ausencia». En textos al usuario se dice «complemento»,
nunca «bono».

### Piezas por capa (módulo Payroll)

| Pieza | Capa | Patrón del repo |
|---|---|---|
| `GeneralIllnessTopUp` (enum) | `Modules.Payroll.Domain` | enum de configuración que viaja por nombre, como `TransportFrequency` |
| `CompanyPayrollSettings.GeneralIllnessTopUp` + `Create`/`Update` | Domain | agregado de configuración con versión (R-17) |
| `AbsenceInput.TopUp` (último parámetro, `= None`) | Domain, motor puro | campo opcional al final del registro de entrada, para que la huella vieja no cambie (como `EngineInput.CompensatedVacations`) |
| `MonthAbsence.TopUp` (último parámetro, `= 0m`) | Domain, motor | acumulado del mes que la segunda quincena lee de lo guardado (R-2), como `MonthAbsence.Paid` |
| `AbsencePayRule.TopUp(...)` y su línea; `AbsencePayOutcome.MonthTopUp` | Domain, motor | regla pura con un método público que comparten la línea y la previsualización, como `AbsencePayRule.Amount` |
| `IbcRule`: suma `MonthTopUp` al IBC de seguridad social, no a ARL ni a parafiscales | Domain, motor | las tres bases del mes de `IbcOutcome` |
| `PayrollSummary.AbsencePay` suma también `absence_complement:` | Domain, motor | totales por prefijo de código |
| `AbsenceInputBuilder.BuildAsync(..., GeneralIllnessTopUp topUp, ...)` decide qué ausencia lleva `TopUp` | Application | constructor de entradas del motor; la huella sólo cambia donde el ajuste aplica |
| `LiquidationPlanner` pasa el ajuste guardado al builder | Application | lee la configuración una vez por plan |
| `InputFingerprint.Of` quita `topUp` en `None` y `prior.absences[].topUp` en 0 | Application | «un input sin X hashea como antes de que existiera» |
| `PreviewAbsenceHandler` suma el complemento a `estimatedAmount` | Application | misma regla que el motor (`AbsencePayRule.Amount`) |
| `PayrollSettingsRequest`/`Dto`, validador, `UpdatePayrollSettingsHandler`, `PayrollSettingsComposer` | Application | CQ propio, FluentValidation → 422 `validation.failed` con `errors`, auditoría por outbox (`PayrollSupport.PublishAudit` con la lista de campos cambiados) |
| Columna `general_illness_top_up` + `CHECK` + migración | Infrastructure | `HasConversion<string>().HasMaxLength(32).HasDefaultValue(...)` y `In<TEnum>` como `vacations.kind` |
| `PayrollEngine.Version` → `2026.12.6` | Domain | R-26: todo cambio de regla sube la versión |

### Cómo calcula

1. **Quién lleva el ajuste (`AbsenceInputBuilder`).** Una ausencia recibe `TopUp = FirstTwoDays` sólo si la empresa lo
   tiene prendido, la ausencia es `GeneralIllness` y **alguno de los días 1 o 2 de la cadena cae en esta quincena**. Con
   `first = Max(from, period.StartDate)` y `ordinal(d) = offsets[id] + (d − absence.StartDate) + 1` (la misma cuenta que ya
   da `FirstDayNumber`): `first <= to && ordinal(first) <= 2`. Así:
   - una prórroga (su primer día es el 3 o más) nunca lo lleva;
   - una segunda quincena cuyos días 1 y 2 quedaron en la primera no lo lleva (su huella no cambia);
   - una ausencia que empieza el 15 lo lleva en las dos quincenas (día 1 en la primera, día 2 en la segunda);
   - el resto queda en `None` y su huella es la de hoy.
   No viaja en `EngineSettings` (decisión del spec previo, «Huella, instantáneas y versión»: «viaja en cada
   `AbsenceInput`, no en `EngineSettings`: cambiarlo sólo afecta a quien tiene incapacidad»).
2. **El valor (`AbsencePayRule.TopUp`).** Con `top = here.Where(d => d.DayNumber <= 2)` (sólo los días de esta quincena):
   `máximo(0; redondeo al peso(Σ salario vigente del día ÷ 30 − valor legal de esos días))`. El salario de cada día sale de
   `SalaryOn` (un aumento en medio cuenta día por día, como la licencia remunerada); el valor legal es el mismo
   `Value(absence, top, ...)` sin redondear que ya da `Valor a cargo de la empresa` (con su piso). Se multiplica primero y se
   divide una vez. Devuelve 0 si `TopUp == None`, si el tipo no es `GeneralIllness` o si `top` está vacía.
3. **La línea.** Por cada ausencia con `TopUp == FirstTwoDays` y `top` no vacía, una línea `absence_complement:{id}`
   justo después de su `absence:{id}`: grupo `Earning`, etiqueta «Complemento de ausencia», `SalaryConstitutive: null`,
   aunque valga 0 (el rastro explica por qué). Rastro: fórmula, «Días completados», «Salario de esos días», «Valor legal de
   esos días», valores legales `GeneralIllnessFirst90DaysRate` y `Smmlv`, y nota «Ajuste de la empresa: completa hasta el
   salario ÷ 30; no es un auxilio legal». La etiqueta nunca lleva el tipo.
4. **El mes.** `MonthAbsence.TopUp` = el `TopUp` guardado de la primera (`saved?.TopUp ?? 0`) + el de esta quincena.
   `AbsencePayOutcome.MonthTopUp` = la suma del mes. El pago legal (`Paid`, `IbcPart`, `Amount`) no cambia.
5. **Bases.** `IbcRule`: `ibc = techo(mín(máx(raw + vacaciones + MonthIbcPart + MonthTopUp; piso); tope))`. `raw`, el
   total del 40 %, `arlBase` y `ParafiscalBase` no lo ven. El rastro de `ibc` gana «Complementos de ausencia del mes»
   cuando no es 0. Salud, pensión y FSP lo toman solos (salen de `SocialSecurityIbc`).
6. **Provisiones: no cambian.** Los días de ausencia ya entran a salario vigente ÷ 30 como tiempo de servicio (C-8,
   `AbsencePayOutcome.ServiceValue`); sumar el complemento los contaría dos veces. Coincide con la inferencia de la tarjeta
   (no es salario).
7. **Totales.** `PayrollSummary.AbsencePay` suma `absence:` y `absence_complement:`; de ahí salen `TotalEarned`, el neto,
   `PayrollTotalsDto.absencePay` y la columna «Ausencias» del Excel (`PayrollColumnLayouts` lee `summary.AbsencePay`).
8. **Huella.** `InputFingerprint.Of` quita `topUp` de cada ausencia cuando es `"None"` y `topUp` de cada
   `prior.absences[]` cuando es 0. Con el ajuste apagado, o prendido para quien no tiene días 1-2 en la quincena, ninguna
   huella cambia. `sourceChanged` se calcula al leer un `Liquidated` re-planeándolo: no hay escritura ni marcado en el
   `PUT`. `Approved` y `Closed` se leen de su foto.
9. **Previsualización.** `PreviewAbsenceHandler` lee la configuración de la empresa y, por cada quincena, arma el
   `AbsenceInput` con `TopUp = FirstTwoDays` si está prendido y el tipo es `GeneralIllness` (la regla filtra los días ≤ 2
   sola) y suma `AbsencePayRule.TopUp(input, DaysOf(quincena), legal, salaries)` a `AbsencePayRule.Amount(...)`.
10. **Configuración.** `PayrollSettingsRequest` gana `string? GeneralIllnessTopUp = null` al final. Validador:
    `null` vale; otro valor debe ser un miembro de `GeneralIllnessTopUp` por nombre. Handler: ausente o `null` conserva lo
    guardado (o `None` en el primer guardado); el cambio entra en la lista `changed` de la auditoría como
    `generalIllnessTopUp` (en el primer guardado va con los otros cinco). `PayrollSettingsDto` gana
    `string GeneralIllnessTopUp` después de `DualControl`, siempre presente (`None` con `version: 0`).

### Alternativas descartadas

- **El ajuste en `EngineSettings` (camino corto):** cambia la huella de todos los empleados de la empresa y marca
  `sourceChanged` en quincenas sin esos días, contra el criterio «ninguna otra» y contra el spec previo.
- **Sumar el complemento dentro de la línea `absence:{id}`:** mezcla el auxilio legal (lo que la EPS reconoce) con lo que
  la empresa regala; la tarjeta y el spec previo piden línea aparte.
- **Guardar el complemento dentro de `MonthAbsence.IbcPart`:** la segunda quincena recalcula `IbcPart` desde `Paid` y lo
  perdería; un campo propio sigue el patrón de R-2 (lo que se pagó de verdad).
- **Recalcular el complemento de la primera quincena desde la segunda:** depende de la configuración de hoy y no de lo
  pagado; la segunda quedaría con una huella que cambia por el ajuste aunque sus días no sean 1 o 2.
- **Marcar `outdated` las quincenas al guardar el ajuste:** la tarjeta dice «nada automático»; `sourceChanged` ya sale de
  la huella.
- **Sumarlo a provisiones o a parafiscales:** doble conteo en provisiones (C-8) y contra la inferencia aprobada.
- **Una columna `boolean` (como proponía D-18):** el contrato aprobado es un enum, que deja lugar a «los demás días» sin
  otra migración.

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
|---|---|
| Enum `GeneralIllnessTopUp` | `src/Modules/Payroll/Modules.Payroll.Domain/TransportFrequency.cs` |
| Columna con default y `CHECK` | `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollDbContext.cs` (`vacation.Kind` con `HasDefaultValue(VacationKind.Enjoyed)`, `CK_vacations_kind` con `In<VacationKind>`) |
| Migración aditiva | `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/Migrations/20261203192657_AddVacationKind.cs` |
| Campo del `PUT` que ausente conserva lo guardado | `src/Modules/Payroll/Modules.Payroll.Application/SaveConcept.cs` (línea 111, `DefaultOccasional`) |
| Regla del validador por nombre de enum | `src/Modules/Payroll/Modules.Payroll.Application/PayrollRequestValidators.cs` (`TransportFrequency`, `EnumNames.TryParse`) |
| Diff y auditoría del campo | `src/Modules/Payroll/Modules.Payroll.Application/UpdatePayrollSettings.cs` (`PayrollSupport.Diff`) |
| Método público de la regla compartido con la previsualización | `AbsencePayRule.Amount` en `src/Modules/Payroll/Modules.Payroll.Domain/Engine/AbsencePayRule.cs` |
| Línea con rastro y valores legales | `AbsencePayRule.Line` y `LegalValuesOf` (mismo archivo) |
| Acumulado del mes leído de lo guardado | `MonthAbsence.Paid` y `saved?.Paid` en `AbsencePayRule.Compute` |
| Campo opcional que no cambia la huella | `src/Modules/Payroll/Modules.Payroll.Application/InputFingerprint.cs` (`occasional`, `prior.compensatedVacationPay`) |
| Prefijo en los totales | `src/Modules/Payroll/Modules.Payroll.Domain/Engine/PayrollSummary.cs` (`PrefixSum`) |
| Rastro de una parte en el IBC | `src/Modules/Payroll/Modules.Payroll.Domain/Engine/IbcRule.cs` («Parte de ausencias») |
| Pruebas de oro del motor | `tests/Modules/Payroll/Modules.Payroll.UnitTests/Engine/AbsenceGoldenTests.cs` |
| Prueba de huella con literal de hoy | `tests/Modules/Payroll/Modules.Payroll.UnitTests/InputFingerprintTests.cs` (`NoVacationsKeepsTodaysFingerprint`) |
| Prueba del builder | `tests/Modules/Payroll/Modules.Payroll.UnitTests/AbsenceInputBuilderTests.cs` |
| Integración de configuración | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollSettingsApiTests.cs` (`TheFirstSaveUsesIfMatchZero`, `InvalidSettingsAre422WithFieldErrors`) |
| Integración de `sourceChanged` | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollAbsencesPeriodsApiTests.cs` (`ALiquidatedQuincenaThatGainsAnAbsenceGetsOutdatedAndSourceChanged`, `AGeneralIllnessIsLiquidatedInItsTwoQuincenas`) |
| Evidencia de API | `tests/Shared/ApiEvidence.cs`, usado en `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/HireFrozenPayrollGuardApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: **el `Up` de una migración nunca borra datos.** Esta agrega una columna con default y un
  `CHECK` que las filas de hoy cumplen (`'None'`); el `Down` quita el `CHECK` y la columna. Antes del merge se revisa el
  `Up` y se le informa al owner.
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (campos, códigos y rutas son los del contrato);
  commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Convenciones: BFF (el DTO lleva el campo siempre, y el motivo en un comentario); aislamiento de tenant
  doble (sin cambio: mismas políticas y `PayrollAuthorization`); validador de FluentValidation para que el 422 traiga
  `errors.generalIllnessTopUp`; auditoría en la misma transacción (outbox de `IPayrollAuditPublisher`).
- `CLAUDE.md` § Gotchas: editar los `.cs` con la herramienta de edición, nunca con `Set-Content`; un subagente en
  worktree usa rutas absolutas del worktree.
- `.claude/rules/build-y-despliegue.md`: migración expand/contract (esta es **aditiva**: los pods viejos no escriben la
  columna y el default la llena) y se genera con `dotnet ef migrations add AddGeneralIllnessTopUp --project
  src/Modules/Payroll/Modules.Payroll.Infrastructure --context PayrollDbContext -o Persistence/Migrations`.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica nueva se prueba con unitarias; Postgres sólo para lo que toca la
  base (configuración, liquidación, `sourceChanged`, previsualización); integración filtrada por nombre; motor Kiri.
- `.claude/rules/sql-entre-modulos.md`: revisado; `src/Bootstrapper/CompanyUsageChecker.cs` nombra
  `payroll.company_settings` sólo por su FK, no lee la columna nueva. Nada que tocar.
- Spec previo `2026-12-03-payroll-ausencias-design.md`: nada de salud en etiquetas, logs, auditoría ni mensajes
  (D-16); el ajuste viaja en `AbsenceInput`; R-26 sube la versión.

## 5. Archivos

Producción (todo bajo `src/Modules/Payroll/`):

| Archivo | Responsabilidad |
|---|---|
| `Modules.Payroll.Domain/GeneralIllnessTopUp.cs` (nuevo) | enum `None`, `FirstTwoDays` |
| `Modules.Payroll.Domain/CompanyPayrollSettings.cs` | propiedad, `DefaultGeneralIllnessTopUp = None`, parámetro en `Create` y `Update` |
| `Modules.Payroll.Domain/Engine/AbsenceInput.cs` | `GeneralIllnessTopUp TopUp = GeneralIllnessTopUp.None` al final |
| `Modules.Payroll.Domain/Engine/MonthAccumulators.cs` | `MonthAbsence(..., decimal TopUp = 0m)` |
| `Modules.Payroll.Domain/Engine/AbsencePayRule.cs` | `TopUpCodePrefix`, `TopUp(...)`, línea `absence_complement:`, `MonthTopUp` en `AbsencePayOutcome`, `TopUp` en `MonthAbsence` |
| `Modules.Payroll.Domain/Engine/IbcRule.cs` | suma `MonthTopUp` al IBC de seguridad social y lo traza |
| `Modules.Payroll.Domain/Engine/PayrollSummary.cs` | `AbsencePay` suma `absence_complement:` |
| `Modules.Payroll.Domain/Engine/PayrollEngine.cs` | `Version = "2026.12.6"` |
| `Modules.Payroll.Application/AbsenceInputBuilder.cs` | parámetro `topUp` y la condición de §2 «Cómo calcula» 1 |
| `Modules.Payroll.Application/LiquidationPlanner.cs` | pasa `saved?.GeneralIllnessTopUp ?? CompanyPayrollSettings.DefaultGeneralIllnessTopUp` |
| `Modules.Payroll.Application/InputFingerprint.cs` | quita `topUp` en `None` y `prior.absences[].topUp` en 0 |
| `Modules.Payroll.Application/PreviewAbsence.cs` | lee la configuración y suma el complemento a `estimatedAmount` |
| `Modules.Payroll.Application/PayrollRequests.cs` | `string? GeneralIllnessTopUp = null` |
| `Modules.Payroll.Application/PayrollRequestValidators.cs` | regla de `GeneralIllnessTopUp` |
| `Modules.Payroll.Application/PayrollDtos.cs` | `PayrollSettingsDto.GeneralIllnessTopUp`, con el porqué en el comentario |
| `Modules.Payroll.Application/UpdatePayrollSettings.cs` | conserva lo guardado si viene ausente, diff y auditoría |
| `Modules.Payroll.Application/GetPayrollSettings.cs` | `PayrollSettingsComposer` devuelve el campo (`None` con versión 0) |
| `Modules.Payroll.Infrastructure/Persistence/PayrollDbContext.cs` | columna `general_illness_top_up` y `CK_company_settings_general_illness_top_up` |
| `Modules.Payroll.Infrastructure/Persistence/Migrations/<ts>_AddGeneralIllnessTopUp.cs` (+ `.Designer.cs`, snapshot) | `AddColumn` con default `'None'` y `AddCheckConstraint`; `Down` los quita |

Pruebas:

| Archivo | Responsabilidad |
|---|---|
| `tests/Modules/Payroll/Modules.Payroll.UnitTests/Engine/AbsenceGoldenTests.cs` | casos de oro del complemento (U1 a U7) |
| `tests/Modules/Payroll/Modules.Payroll.UnitTests/Engine/EngineTestData.cs` | `Absence(..., GeneralIllnessTopUp topUp = None)` |
| `tests/Modules/Payroll/Modules.Payroll.UnitTests/Engine/PayrollEngineTests.cs` | versión `2026.12.6` (sólo el literal) |
| `tests/Modules/Payroll/Modules.Payroll.UnitTests/InputFingerprintTests.cs` | F1 a F3 |
| `tests/Modules/Payroll/Modules.Payroll.UnitTests/AbsenceInputBuilderTests.cs` | B1 |
| `tests/Modules/Payroll/Modules.Payroll.UnitTests/PayrollRequestValidatorsTests.cs` | V1 |
| `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollSettingsApiTests.cs` | S1 a S4 (S2 y S4 dejan evidencia) |
| `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollAbsencesPeriodsApiTests.cs` | I1 e I2 (I1 deja evidencia) |
| `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollAbsencesApiTests.cs` | P1 |

## 6. Pasos

Dos bloques, un implementador cada uno; cada paso es un commit. RED de compilación: la evidencia es la salida del build.
La integración corre filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`); el gate lo corre quien cierra la rama.

Datos de las pruebas del motor: los de `EngineTestData` (salario 3.000.000, SMMLV 1.750.905, IBC tecleado 3.000.000,
tasa 0,6667). Datos de integración: los del escenario de `PayrollAbsencesPeriodsApiTests` (diciembre de 2026, salario
3.000.000, sin mes anterior liquidado: la base es el salario).

### Bloque 1 — motor y huella (Domain y Application, sólo unitarias)

**Paso 1. El complemento en el motor.** `feat(payroll): pay the general illness top-up on days 1 and 2`

Primero, en `AbsenceGoldenTests` (y el parámetro `topUp` en `EngineTestData.Absence`), en RED por compilación:

- **U1 `TheTopUpCompletesDaysOneAndTwoOfTheExample`**: noviembre, ausencia del 6 al 15 con `FirstTwoDays`. Afirma la línea
  `absence:` en 666.700; una sola línea `absence_complement:{id}` en **66.660**, `Earning`, etiqueta «Complemento de
  ausencia», `SalaryConstitutive` nulo, sin «Incapacidad» en la etiqueta; rastro «Días completados» 2, «Salario de esos
  días» 200.000 y «Valor legal de esos días» 133.340; `Summary.AbsencePay` 733.360; `TotalEarned` = 500.000 + 666.700 +
  66.660 + 41.516.
- **U2 `WithoutTheTopUpThereIsNoComplementLine`**: el mismo caso con `None`: ninguna línea `absence_complement:`,
  `AbsencePay` 666.700 e IBC 1.166.700. Y `TheExampleOfTheSpec` y el resto del archivo pasan **sin editarse** (criterio
  «con None, idéntica a la de hoy»).
- **U3 `TheTopUpEntersHealthAndPensionButNotArlNorParafiscals`**: `Month(...)` del ejemplo con `FirstTwoDays`. IBC de la
  primera 1.233.360 y del mes **2.733.360** (2.000.000 + 666.700 + 66.660); salud del trabajador 49.334 + 60.000 =
  **109.334** (4 % de 2.733.360 = 109.334,4) y pensión igual; ARL total **10.500** y caja **80.000**, iguales que sin el
  ajuste; cesantías de la primera **128.408**, igual (provisiones sin cambio); el rastro de `ibc` trae «Complementos de
  ausencia del mes» 66.660 en la segunda.
- **U4 `AnExtensionDoesNotRepeatTheTopUp`**: segunda quincena de noviembre, ausencia del 25 al 30 con `firstDay: 11` y
  `FirstTwoDays`: ninguna línea `absence_complement:` y `AbsencePay` 400.020.
- **U5 `WhenTheLegalValueCoversTheSalaryTheTopUpIsZero`**: ejemplo con IBC 4.500.000 y `FirstTwoDays`: legal de los días
  1 y 2 = 4.500.000 × 0,6667 × 2 ÷ 30 = 200.010 ≥ 200.000 → la línea existe con **0**.
- **U6 `DayTwoInTheSecondHalfIsCompletedThereAndTheMonthKeepsTheFirstHalfsTopUp`**: ausencia del 15 al 18 de noviembre
  con `FirstTwoDays`. Primera: ausencia 66.670, complemento **33.330**, IBC 1.500.000 (1.400.000 + 66.670 + 33.330),
  `Month.Absences[0].TopUp` 33.330. Segunda: ausencia 200.010, complemento **33.330**, IBC del mes **2.933.340**
  (2.600.000 + 266.680 + 66.660).
- **U7 `ARaiseOnDayTwoCompletesWithTheSalaryOfEachDay`**: salario 3.000.000 y otro registro de 3.600.000 desde el 7 de
  noviembre (como `ARaiseInTheMiddleOnlyMovesThePaidLeave`), ausencia del 6 al 15 con `FirstTwoDays`: complemento
  (3.000.000 + 3.600.000) ÷ 30 − 133.340 = **86.660**; la ausencia sigue en 666.700.

Luego, el cambio: `GeneralIllnessTopUp.cs`; `AbsenceInput.TopUp`; `MonthAbsence.TopUp`; en `AbsencePayRule`:

```csharp
public const string TopUpCodePrefix = "absence_complement:";

/// <summary>Lo que la empresa completa en <paramref name="here"/>; lo usan la línea y la previsualización.</summary>
public static decimal TopUp(
    AbsenceInput absence, IReadOnlyList<AbsenceDay> here, LegalValueSet legal, IReadOnlyList<SalarySegmentSource> salaries);
```

`AbsencePayOutcome` gana `decimal MonthTopUp` (con `0m` en `None`); `IbcRule` lo suma como en §2 «Cómo calcula» 5;
`PayrollSummary.AbsencePay` suma `TopUpCodePrefix`; `PayrollEngine.Version = "2026.12.6"` y su literal en
`PayrollEngineTests`. GREEN: `dotnet test tests/Modules/Payroll/Modules.Payroll.UnitTests`.

**Paso 2. La huella no cambia con el ajuste apagado.** `feat(payroll): keep the fingerprint without the top-up`

Primero, en `InputFingerprintTests`:

- **F1 `AnAbsenceWithoutTopUpKeepsTodaysFingerprint`**: una entrada con una ausencia (`None`) da el literal que la misma
  entrada daba **antes** del paso 1. El literal se toma corriendo la prueba sobre `develop` (o sobre el commit anterior al
  paso 1) y se pega; RED: tras el paso 1 la huella incluye `"topUp":"None"` y no cuadra.
- **F2 `TheTopUpChangesIt`**: la misma entrada con `FirstTwoDays` da otra huella.
- **F3 `APriorAbsenceWithoutTopUpKeepsTodaysFingerprint`**: una segunda quincena con `Prior.Absences = [new(id, 66_670m,
  66_670m)]` (sin `TopUp`) da el literal de antes; con `TopUp` 33.330, otra.

Cambio: `InputFingerprint.Of` quita `topUp` de cada `absences[]` cuando vale `"None"` y de cada `prior.absences[]` cuando
vale 0, con el mismo comentario que `occasional`. GREEN: las tres y el resto de `InputFingerprintTests` sin editar.

**Paso 3. Quién lleva el ajuste.** `feat(payroll): carry the top-up only where days 1 or 2 fall`

Primero, en `AbsenceInputBuilderTests`, **B1 `TheTopUpReachesOnlyAGeneralIllnessWithDayOneOrTwoInTheQuincena`**
(`[Theory]`), con `topUp: FirstTwoDays` salvo el último caso:

| Caso | Quincena | Ausencias | `TopUp` esperado |
|---|---|---|---|
| inicial dentro | 1-15 nov | `GeneralIllness` 6-15 nov | `FirstTwoDays` |
| prórroga | 16-30 nov | inicial 6-15 nov, prórroga 16-20 nov | prórroga: `None` |
| días 1-2 en la primera | 16-30 nov | `GeneralIllness` 14-18 nov | `None` |
| empieza el 15 | 16-30 nov | `GeneralIllness` 15-18 nov | `FirstTwoDays` (día 2 = 16) |
| otro tipo | 1-15 nov | `WorkAccident` 6-15 nov | `None` |
| apagado | 1-15 nov | `GeneralIllness` 6-15 nov, `topUp: None` | `None` |

RED por compilación (`BuildAsync` no tiene el parámetro). Cambio: `BuildAsync(period, employeeId, contract, absences,
legal, GeneralIllnessTopUp topUp, cancellationToken)` con la condición de §2 «Cómo calcula» 1; `LiquidationPlanner` pasa
lo guardado. Los demás llamadores de `BuildAsync` en pruebas se actualizan con `None`. GREEN: el proyecto de unitarias.

Revisión del bloque 1 (una sola) antes de seguir.

### Bloque 2 — configuración, persistencia, previsualización y liquidación (con integración)

**Paso 4. El validador.** `feat(payroll): validate the general illness top-up setting`

Primero, en `PayrollRequestValidatorsTests`, **V1 `TheTopUpIsOptionalButMustBeAKnownName`** (`[Theory]`): `null`,
`"None"` y `"FirstTwoDays"` pasan; `"AllDays"`, `"firstTwoDays"` y `"1"` fallan en `GeneralIllnessTopUp`. RED por
compilación. Cambio: `PayrollSettingsRequest.GeneralIllnessTopUp` y la regla
`Must(value => value is null || EnumNames.TryParse<GeneralIllnessTopUp>(value, out _))` con mensaje «Elige una opción
válida para completar la incapacidad (None o FirstTwoDays).».

**Paso 5. Guardar y devolver el ajuste.** `feat(payroll): save and return the general illness top-up`

Primero, en `PayrollSettingsApiTests` (RED: el `GET` no trae el campo):

- **S1 `TheTopUpIsNoneUntilSaved`**: `GET` de una empresa sin configuración → `generalIllnessTopUp: "None"` con `version:
  0`.
- **S2 `ThePutSavesTheTopUpAndTheGetReturnsIt`**: `PUT` con `If-Match: "0"` y `generalIllnessTopUp: "FirstTwoDays"` →
  200 con el campo; el `GET` lo devuelve; la auditoría `SettingsUpdated` de esa empresa existe. Deja la evidencia
  **`PayrollSettings_put_top_up_first_two_days.json`** con `ApiEvidence.WriteAsync` (petición y respuesta del `PUT`).
- **S3 `APutWithoutTheTopUpKeepsTheSavedOne`**: guarda `FirstTwoDays`; un `PUT` sin el campo y otro con `null` (los dos
  con la versión vigente) responden `FirstTwoDays`.
- **S4 `AnUnknownTopUpIs422OnItsField`**: `PUT` con `generalIllnessTopUp: "AllDays"` → 422 `validation.failed` con
  `errors.generalIllnessTopUp` (`HasError(problem, "generalIllnessTopUp")`). Deja la evidencia
  **`PayrollSettings_put_unknown_top_up_422.json`**.

Cambio: dominio (`CompanyPayrollSettings`), `PayrollSettingsDto`, `PayrollSettingsComposer`,
`UpdatePayrollSettingsHandler` (ausente o nulo conserva; `Diff` de `generalIllnessTopUp`), `PayrollDbContext` y la
migración `AddGeneralIllnessTopUp` (generada con el comando de §4). Antes de commitear, revisar que el `Up` sólo tenga
`AddColumn` y `AddCheckConstraint`. GREEN: las cuatro, más `InvalidSettingsAre422WithFieldErrors` y
`UnsavedSettingsAreTheDefaultsAtVersionZero` sin editar (si esta última compara el cuerpo entero, sólo se le suma
`generalIllnessTopUp: "None"` y se dice en el commit).

**Paso 6. Previsualización y liquidación.** `feat(payroll): preview and liquidate the top-up`

Primero (RED: el complemento no se paga ni se previsualiza):

- **P1 `ThePreviewIncludesTheTopUp`** (`PayrollAbsencesApiTests`): con `FirstTwoDays` guardado, la previsualización de una
  `GeneralIllness` del 14 al 18 de diciembre da `estimatedAmount` **400.010** (133.340 + 200.010 + 66.660); con `None`,
  333.350.
- **I1 `TheTopUpOutdatesALiquidatedQuincenaWithDaysOneAndTwo`** (`PayrollAbsencesPeriodsApiTests`): ausencia del 14 al
  18 de diciembre, primera quincena `Liquidated` (`sourceChanged` falso). `PUT` del ajuste en `FirstTwoDays` → el período
  sigue `Liquidated`, `outdated` falso y **`sourceChanged` verdadero**. Se liquida de nuevo: `sourceChanged` falso, la
  ausencia sigue en 133.340, la línea `absence_complement:{id}` vale **66.660**, `summary.absencePay` del empleado y
  `totals.absencePay` del período valen 200.000. Deja la evidencia **`PayrollLiquidation_top_up_line.json`** con el
  `GET .../periods/{periodId}/employees/{employeeId}` tras liquidar de nuevo.
- **I2 `TheTopUpLeavesAnApprovedQuincenaAndAnExtensionsQuincenaAlone`**: inicial del 14 al 15 y prórroga del 16 al 18 de
  diciembre. Primera `Approved`, segunda `Liquidated`. `PUT` en `FirstTwoDays` → ninguno de los dos queda con
  `sourceChanged` y los totales de la aprobada no cambian. Se liquida de nuevo la segunda: no hay línea
  `absence_complement:` (la prórroga no repite los días 1 y 2).

Cambio: `PreviewAbsenceHandler` recibe `ICompanyPayrollSettingsRepository` y suma `AbsencePayRule.TopUp` como en §2
«Cómo calcula» 9. La liquidación ya queda cubierta por los pasos 1 a 3; si alguna falla, el arreglo va en esas piezas, no
en el handler de liquidar. GREEN: P1, I1 e I2 filtradas; al final del bloque, las clases `PayrollSettingsApiTests`,
`PayrollAbsencesApiTests` y `PayrollAbsencesPeriodsApiTests` completas, una vez, en fila.

**Cobertura de los criterios:** 666.700 y 66.660 → U1 (y 66.660 de punta a punta en I1); None idéntica → U2, F1, F3 y el
archivo de oro sin editar; PUT, GET y conservar → S1 a S3; desactualiza sólo la de los días 1 o 2 → I1, I2, B1, F2;
prórroga sin complemento → U4, B1, I2; salud y pensión sí, parafiscales no → U3.

**Evidencia** (contrato de `docs/evidencia.md` del plugin `qcode-dev-ai` 0.33.0: `{ prueba, peticion, respuesta }` en
`TestResults/evidencia/` bajo la raíz del worktree, con `tests/Shared/ApiEvidence.cs`, sólo datos de seed):

| Archivo | Prueba que lo deja |
|---|---|
| `PayrollSettings_put_top_up_first_two_days.json` | S2 `ThePutSavesTheTopUpAndTheGetReturnsIt` |
| `PayrollSettings_put_unknown_top_up_422.json` | S4 `AnUnknownTopUpIs422OnItsField` |
| `PayrollLiquidation_top_up_line.json` | I1 `TheTopUpOutdatesALiquidatedQuincenaWithDaysOneAndTwo` |

## 7. Atajos prohibidos

- Poner el ajuste en `EngineSettings` o leer la configuración dentro del motor: cambia la huella de toda la empresa.
- Sumar el complemento a la línea `absence:{id}` o a `MonthAbsence.Paid`/`IbcPart`.
- Calcular el complemento en `PreviewAbsence` con una fórmula propia en vez de `AbsencePayRule.TopUp`.
- Marcar `outdated` o tocar períodos desde `UpdatePayrollSettingsHandler`.
- Sumar el complemento a `raw`, al total del 40 %, a `arlBase`, a `ParafiscalBase` o a provisiones.
- Editar los literales de `InputFingerprintTests` o los casos de `AbsenceGoldenTests` que ya existen para que pasen: si
  cambian, el ajuste apagado dejó de ser «idéntico a hoy».
- Una prueba de oro con el valor esperado calculado con la misma fórmula del código; los números van literales, con la
  cuenta en el comentario.
- Tipo de ausencia o diagnóstico en la etiqueta, en la auditoría, en logs o en mensajes de error.
- Un `Up` que borre, pise o convierta datos.
- Evidencia tomada a mano (un `curl` o una captura): sale de S2, S4 e I1.
- Datos reales en una captura o un `.json`: sólo datos de seed del harness.

## 8. Lo que queda al criterio del implementador

- El texto exacto de la fórmula y de la nota del rastro, siempre sin tipo ni diagnóstico y diciendo que es ajuste de la
  empresa.
- Si `TopUp` y la línea comparten un helper privado con `Line` (por ejemplo, los valores legales), mientras no cambie el
  rastro de `absence:`.
- El orden de los parámetros nuevos en `Create`/`Update` de `CompanyPayrollSettings` (requeridos, no opcionales).
- Cómo arma cada escenario de integración con los helpers que ya tienen las clases (`NewSceneAsync`, `LiquidatedAsync`,
  `ApprovedAsync`, `OpenSecondHalfAsync`).
- El timestamp de la migración.

### Notas para quien cierra la rama

- **Choque probable con `feature/absence-preview-base`** (todavía fuera de `develop`): toca
  `Modules.Payroll.Application/PreviewAbsence.cs` y `AbsenceDtos.cs`. Esta rama toca `PreviewAbsence.cs` (constructor y
  `EstimateAsync`) y no `AbsenceDtos.cs`. Quien mergee segundo resuelve a mano y corre P1 y las pruebas de preview de la
  otra rama.
- **`PayrollEngine.Version`**: otra rama que suba la versión choca en el literal y en `PayrollEngineTests`; gana la mayor
  más uno.
- **Consumidores de la lista de líneas por prefijo**, verificado: en el backend sólo `PayrollSummary` (que alimenta
  `PayrollTotalsDto` y la columna «Ausencias» de `Excel/PayrollColumnLayouts.cs`) y `LiquidatePeriod` (`recurring:`, no
  afectado). En `qep-frontend` (rama `develop`, 2026-12-13) nada agrupa líneas por prefijo de código: la línea nueva se
  pinta como cualquier otra.
- **Efecto en cadena, no por el ajuste:** al volver a liquidar una primera quincena que gana complemento, una segunda
  `Liquidated` del mismo mes queda con `sourceChanged`, porque su IBC lee lo que pagó la primera (comportamiento de hoy con
  cualquier cambio de la primera). Guardar el ajuste por sí solo no la marca (I2, F3).
- Tarjeta del frontend (<https://trello.com/c/QS2HXbqQ>): contrato final = el de §1, más la línea
  `absence_complement:{absenceId}` con etiqueta «Complemento de ausencia» y su efecto en `estimatedAmount`.
