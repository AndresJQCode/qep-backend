# Nómina: el preview de ausencias devuelve la base (IBC del mes anterior) que usa

Tarjeta: Trello `zQIiaSOf` (<https://trello.com/c/zQIiaSOf>), «[backend] Nómina: el preview de ausencias devuelve la base (IBC
del mes anterior) que usa». Rama: `feature/absence-preview-base` (desde `develop` `78b298d4b`). Viene del frontend, rama
`feature/payroll-absence-period-hint`. Spec del contrato actual: `docs/superpowers/specs/2026-12-03-payroll-ausencias-design.md`
(«Contrato HTTP», «Preview», A-3). Sin comentarios del owner en la tarjeta. Sin migración.

## 1. Qué y por qué

Pedido literal del owner (2026-12-13, copiado de la tarjeta):

> a la hora de registrar una ausencia debería indicar el valor del IBC del mes anterior

El diálogo «Registrar ausencia» ya muestra los días por quincena, quién paga, el ordinal y el valor estimado, pero no la base
con que se calcula. Esa base la decide el backend (`AbsenceInputBuilder.BaseOf`: el IBC liquidado en QEP del mes anterior al
inicio de la cadena, si no el tecleado en la inicial, si no el salario del día anterior) y la capa con el tope de 25 SMMLV
(`AbsenceBase.CappedBy`, A-3). El frontend no la puede reconstruir: es BFF (`CLAUDE.md` § Convenciones del backend).

Prototipo: no hay línea `Prototipo:` en la tarjeta.
Necesidad: no hay línea `Necesidad:` en la tarjeta.

Evidencia: API

### Contrato (verificado en el código de `develop` `78b298d4b`)

- Ruta `POST /api/v1/tenants/{tenantId}/payroll/companies/{companyId}/employees/{employeeId}/absences/preview`, sin cambio.
  **Permisos (corrige a la tarjeta):** la política del endpoint es `PayrollPermissions.PeriodManage`
  (`PayrollEndpoints.cs:143-144`) y el handler exige **los dos**, `PeriodRead` **y** `PeriodManage`
  (`PreviewAbsence.cs:31-33` con `PayrollAuthorization.EnsureAsync`, que usa `permissions.All`). La tarjeta dice que el handler
  «admite también PeriodRead»: no es «o», es «y». No cambia.
- Request `AbsencePreviewRequest`: sin cambio.
- Respuesta `AbsencePreviewDto` suma, al final, `base: AbsenceBaseDto | null`:

  ```json
  { "quincenas": [...], "paidBy": [...], "firstDayNumber": 1, "estimatedAmount": 733370,
    "base": { "ibc": 3000000, "days": 30, "source": "Salary" } }
  ```

  - `ibc` (`decimal`): la base **ya capada** con la foto legal de la quincena que contiene el inicio de la ausencia; es la misma
    cifra que el motor pone en `AbsenceInput.PreviousMonthIbc` y en la traza («IBC del mes anterior»).
  - `days` (`int`): los días cotizados de esa base (`AbsenceInput.PreviousMonthDays`): 30 con `Typed` y `Salary`; los del mes
    parcial con `Qep`.
  - `source` (`string`): el nombre del enum `VacationIbcSource`: `Qep`, `Typed` o `Salary`.
  - En una prórroga, la base de la inicial de su cadena (la del primer eslabón, como el motor).
  - `null` cuando la ausencia no usa base o no se puede resolver: tipo que la nómina no liquida desde el primer día de la
    candidata (`Maternity`, `Paternity`, `UnpaidLeave`, o una prórroga de incapacidad común que empieza en el día 181 o después),
    contrato sin registros de salario, o la quincena del inicio sin valores legales (`payroll.legal_parameter.missing`).
  - Ausente en la respuesta = backend viejo (para el frontend).
- Errores: ninguno nuevo. No cambian los códigos 422, `AbsenceDto` (la base va **sólo** en el preview) ni el cálculo del monto.

### Criterios de aceptación

- **CA-1.** Una incapacidad común sin IBC tecleado ni mes anterior liquidado en QEP devuelve
  `base = { ibc: 3000000, days: 30, source: "Salary" }` (salario de la escena) junto al `estimatedAmount` de hoy (733 370).
- **CA-2.** Con `previousMonthIbc` 2 400 000 en el cuerpo, `base = { ibc: 2400000, days: 30, source: "Typed" }`, en
  `GeneralIllness`, `WorkAccident` y `PaidLeave`.
- **CA-3.** Una prórroga devuelve la base de la inicial de su cadena: inicial guardada con 2 400 000 tecleado, prórroga
  previsualizada con otro valor tecleado (9 000 000) ⇒ `base.ibc = 2400000`, `source = "Typed"`.
- **CA-4.** La base mostrada es la capada: tecleado 60 000 000 ⇒ `base.ibc = 43772625` (25 × 1 750 905), `source = "Typed"`,
  `days = 30`; es la misma base con que el motor calcula el `estimatedAmount`.
- **CA-5.** `UnpaidLeave` (y `Maternity`/`Paternity`) ⇒ `base = null`.
- **CA-6.** Una incapacidad común que alcanza el día 181 (2026-12-02 a 2027-05-31) tiene `estimatedAmount = null` pero `base`
  presente (`3000000`, `30`, `Salary`): los días 1 a 180 sí se liquidan con esa base.
- **CA-7.** Una ausencia en un año sin valores legales (2031-03-01 a 2031-03-05) responde 200 con `base = null` y
  `estimatedAmount = null`.
- **CA-8.** Sin las tasas de incapacidad común cargadas, el preview de una incapacidad común trae `estimatedAmount = null` y
  `base` presente (`1750905`, `30`, `Salary`): el tope sólo lee `Smmlv` e `IbcCapSmmlv`.
- **CA-9.** Ninguna respuesta existente cambia en sus campos anteriores (las pruebas del preview siguen verdes sin tocar sus
  afirmaciones).

## 2. Diseño

Todo vive en `Modules.Payroll.Application` (capa Application del módulo Payroll), en el caso de uso de consulta del preview
(patrón CQ propio del repo: `IQuery<T>` + `IQueryHandler<,>`, `PreviewAbsenceHandler`). No se toca Domain, Infrastructure, Api
(salvo que `Produces<AbsencePreviewDto>()` ya cubre el DTO nuevo) ni Bootstrapper.

- **DTO (`AbsenceDtos.cs`).** Record nuevo `AbsenceBaseDto(decimal Ibc, int Days, string Source)` y un parámetro posicional
  más al final de `AbsencePreviewDto`: `AbsenceBaseDto? Base`. El enum viaja con su nombre (`Source.ToString()`), como `Payer`
  en `AbsencePaidByDto`. La nota BFF va en el `<param>` del DTO: la base la decide el backend (QEP, tecleado o salario, capada
  con 25 SMMLV) y la pantalla no puede reconstruirla; por qué `null`; que `Ibc` es mensual sobre `Days`.
- **Handler (`PreviewAbsence.cs`).** Se resuelve la base **una sola vez** y la usan el estimado y la respuesta:
  1. En `HandleAsync`, después de `offsets`: `firstDayNumber = offsets[candidate.Id] + 1`; el contrato vigente en el inicio (la
     misma búsqueda que hoy hace `EstimateAsync`); y la base sin capar
     `previous = await absenceInputs.BaseAsync(head, contract, ct)` **sólo si** `AbsenceSupport.IsLiquidated(type, firstDayNumber)`
     y `contract.Salaries.Count > 0`; si no, `null`.
  2. `EstimateAsync` recibe `previous` y el contrato por parámetro en vez de calcularlos (deja de llamar a `BaseAsync`). Sus
     guardas quedan: `previous is null` o `!IsLiquidatedUpTo(...)` ⇒ `null`. El resto del cálculo no cambia.
  3. La foto legal de una quincena sale de un helper privado único, `LegalOfQuincenaAsync(quincenaStart, byStart, ct)`: la foto
     del período si existe (`PayrollResultMapper.LegalOfAsync`: la guardada si ya se liquidó, si no la vigente en su inicio), y si
     no hay período, `legalValues.ResolveAsync(quincenaStart)`. Es exactamente la regla que hoy está en línea en el bucle del
     estimado (`PreviewAbsence.cs:105-107`); el bucle pasa a usar el helper. La lista de períodos (`byStart`) se lee una vez.
  4. Base mostrada: `previous.CappedBy(await LegalOfQuincenaAsync(QuincenaCalendar.Containing(candidate.StartDate).Start, …))`
     ⇒ `new AbsenceBaseDto(capped.Ibc, capped.Days, capped.Source.ToString())`. Si la foto lanza
     `PayrollDomainException` con `PayrollErrorCodes.LegalParameterMissing` ⇒ `base = null` (mismo `catch` filtrado por código
     que ya usa el estimado; no traga otros errores). **No** se llama a `IllnessRates.CompleteAsync` para la base.

### Decisiones tomadas con el código

- **El tope de 25 SMMLV sí aplica a la base devuelta.** El motor nunca usa la base sin capar: `AbsenceInputBuilder.BuildAsync`
  hace `BaseOf(...).CappedBy(legal)` (línea 80) y el preview hace `previous.CappedBy(legal)` por quincena (línea 113). Mostrar la
  cruda diría una cifra que no se usa (CA-4).
- **De dónde sale la foto legal:** la de la quincena que contiene el inicio de la candidata, con la misma regla del estimado
  (foto del período liquidado, si no la vigente en el inicio de la quincena). Es la quincena del primer día que la ausencia
  paga. En una ausencia que cruza de diciembre a enero con una base por encima del tope, las quincenas de enero capan con el
  SMMLV nuevo; el DTO dice que el tope es el de la quincena del inicio. Un solo valor basta: el caso sólo cambia algo por
  encima de 25 SMMLV y en un cruce de año.
- **Sin valores legales no hay base (`null`), no la cruda.** Sin foto no hay tope que aplicar ni cálculo que la use: el motor
  frena con `payroll.legal_parameter.missing`. Es el mismo criterio que el handler ya tiene para el estimado
  (`PreviewAbsence.cs:71-72`: «a partial amount would be read as the whole one»): una base sin capar se leería como la usada.
- **Qué tipos usan base** (`AbsencePayRule.Value` y `Compute`): `GeneralIllness` (pago y piso), `WorkAccident` (pago y piso) y
  `PaidLeave` (no paga con la base, que paga salario vigente ÷ 30, pero la base entra al IBC del mes: `MonthIbcPart`, C-4).
  `Maternity`, `Paternity` y `UnpaidLeave` no se liquidan (`AbsenceSupport.IsLiquidated` da `false`: el empleado queda
  bloqueado) ⇒ `null`. El criterio es `AbsenceSupport.IsLiquidated(type, firstDayNumber)`, sin lista nueva de tipos: una
  prórroga de incapacidad común que empieza en el día 181 tampoco usa base. Una que sólo **llega** al 181 sí la usa (CA-6).
- **Redondeo:** ninguno nuevo. `Ibc` ya tiene a lo sumo 2 decimales en las tres fuentes: el IBC de QEP es la línea `ibc` del
  motor (redondeada al peso), el tecleado lo valida `AbsenceShape` (máximo 2 decimales), el salario viene de Hr, y el tope
  `CappedBy` redondea a centavos. `Days` es `int`. Redondear otra vez cambiaría la cifra respecto de la que usa el cálculo.
- **«Sin contrato» no ocurre:** `AbsenceRules.CheckAsync` responde 422 `payroll.absence.outside_contract` antes. El único caso
  sin base resoluble es un contrato sin salarios (Hr garantiza uno desde el inicio; `PreviousMonthIbc.SalaryOn` haría `First()`
  sobre una lista vacía): se mantiene la misma guarda que hoy tiene el estimado.

### Alternativas descartadas

- **Camino corto: devolver `AbsenceBase` sin capar** (una llamada a `BaseAsync` y mapear). No: muestra una cifra que el cálculo
  no usa por encima de 25 SMMLV, y la tarjeta pide la base que se usa.
- **Calcular la base dentro de `EstimateAsync` y devolverla en una tupla.** No: el estimado sale antes (`IsLiquidatedUpTo`) en
  casos donde la base sí aplica (CA-6), y mezclaría dos respuestas en un método que hoy tiene una.
- **Mover el capado de la base mostrada a `AbsenceInputBuilder`** (un `ShownBaseAsync`). No: la foto legal del preview depende
  de los períodos y del `IPayrollLegalValues` que ya inyecta el handler, y el builder recibe la foto hecha; duplicaría la regla
  de la foto.
- **Una base por quincena (`bases[]`).** No: la pantalla muestra una base, y sólo difiere por encima del tope en un cruce de
  año. Más contrato sin pedido.
- **Devolverla también en `AbsenceDto`.** No: la tarjeta la limita al preview; en la lista la base puede cambiar cuando se
  liquida el mes anterior (la huella avisa), y congelarla en la lista mentiría.

## 3. Código a imitar

| Pieza nueva | Archivo que hace lo mismo |
|---|---|
| `AbsenceBaseDto` (record con enum como `string`) | `src/Modules/Payroll/Modules.Payroll.Application/AbsenceDtos.cs` (`AbsencePaidByDto`, `Payer` como nombre) |
| Campo opcional al final de un DTO de preview, siempre presente como `null` | `src/Modules/Payroll/Modules.Payroll.Application/AbsenceDtos.cs` (`AbsencePreviewDto.EstimatedAmount`) |
| `catch` filtrado por `LegalParameterMissing` que devuelve `null` | `src/Modules/Payroll/Modules.Payroll.Application/PreviewAbsence.cs:127-130` |
| Foto legal por período o vigente | `src/Modules/Payroll/Modules.Payroll.Application/PreviewAbsence.cs:105-107` y `PayrollResultMapper.LegalOfAsync` |
| Prueba de API que afirma el preview | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollAbsencesApiTests.cs` (`PreviewEstimatesWhatTheQuincenasWouldPay`) |
| Prueba en un año sin valores legales | `PayrollAbsencesApiTests.AnAbsenceInAYearWithoutLegalValuesIsAllowed` (2031) |
| Prueba sin tasas de incapacidad | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollWithoutIllnessRatesApiTests.cs` (`ThePreviewOfAGeneralIllnessHasNoEstimateWithoutItsRates`) |
| Evidencia de API | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollInputsApiTests.cs:126-128` (`HttpRequestMessage` + `ApiEvidence.WriteAsync`) |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Convenciones del backend: **BFF** (la forma la decide la pantalla y el motivo se escribe en el DTO); **los enums
  viajan con su nombre**; un total que no cierra se explica con un campo (aquí `days` y `source`, no una omisión).
- `CLAUDE.md` § Convenciones: **aislamiento de tenant, doble capa**: no cambia (la revalidación ya está en el handler).
- `CLAUDE.md` § Reglas duras: **TDD obligatorio** con RED y GREEN literales; **no inventar** (campos, fuentes y tope salen de
  `AbsenceBase`, `VacationIbcSource` y `AbsenceSupport`); **la autoridad es el código** (la tarjeta se corrige en los permisos).
- `CLAUDE.md` § Cómo se escriben los mensajes: comentarios y `<param>` en español colombiano, tuteando si se dirigen al lector.
- `CLAUDE.md` § Gotchas generales: editar los `.cs` con la herramienta de edición (nunca `Set-Content` de PowerShell 5.1);
  revisar `git diff --cached` sin mojibake; rutas absolutas del worktree.
- `CLAUDE.md` § Verificación: el implementador corre build, unitarias e integración **filtrada por nombre**; nunca el gate.
- Spec `2026-12-03-payroll-ausencias-design.md` A-3 (tope de la base en las tres fuentes, «al liquidar y al previsualizar»).
- `.claude/rules/`: ninguna regla cubre `src/Modules/Payroll/**` (`rrhh.md` es de `src/Modules/Hr/**`). `pruebas-y-entorno-local.md`
  aplica a las pruebas de integración (harness y semillas).
- Glosario (`docs/glosario.md`): no tiene términos de nómina; se usan los del spec 2026-12-03 y del código: **base** /
  **IBC del mes anterior** (`AbsenceBase`, `PreviousMonthIbc`), **días cotizados** (`Days`, `PreviousMonthDays`), **fuente de
  la base** (`VacationIbcSource`), **tope de 25 SMMLV** (`CappedBy`, `IbcCapSmmlv`), **foto legal** (`LegalValueSet`),
  **prórroga** / **cadena** (`ExtensionOf`, `AbsenceChain.Heads`), **quincena** (`QuincenaCalendar`).

## 5. Archivos

| Archivo | Responsabilidad |
|---|---|
| `src/Modules/Payroll/Modules.Payroll.Application/AbsenceDtos.cs` | `AbsenceBaseDto` nuevo y `AbsencePreviewDto.Base`, con la nota BFF en los `<param>` |
| `src/Modules/Payroll/Modules.Payroll.Application/PreviewAbsence.cs` | Resolver la base una vez, `LegalOfQuincenaAsync`, capar con la foto de la quincena del inicio, mapear a `AbsenceBaseDto` |
| `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollAbsencesApiTests.cs` | Pruebas nuevas CA-1 a CA-7 y la evidencia |
| `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollWithoutIllnessRatesApiTests.cs` | CA-8: base presente sin tasas |
| `docs/superpowers/specs/2026-12-03-payroll-ausencias-design.md` | Línea «Preview» (§ Contrato HTTP, ~391): sumar `base` con remisión a este spec (gana el código) |

No aplica snapshot de contrato: no hay snapshot de OpenAPI ni de claves de validación para Payroll (`tests/ArchitectureTests/`
no fija DTO; `EndpointAuthorizationTests` sólo mira políticas, que no cambian). `AbsenceInputBuilder.cs` no cambia
(`BaseAsync` y `CappedBy` ya son `internal`); `AbsenceInputBuilderTests` ya cubre las tres fuentes y el tope.

## 6. Pasos

Un solo bloque (tareas encadenadas sobre los mismos dos archivos), un commit por paso. Las integraciones se corren filtradas por
nombre (`--filter "FullyQualifiedName~<Prueba>"`), en primer plano, con `-e DOCKER_HOST=npipe://./pipe/kiri` en Windows.

1. **DTO y Salary/Typed (CA-1, CA-2, CA-9).**
   - RED: teoría `PreviewReturnsTheBaseItUses(type, ibc, expectedIbc, expectedSource)` en `PayrollAbsencesApiTests`, filas
     `GeneralIllness` sin IBC (`2026-12-10`–`2026-12-20`) ⇒ `3000000`/`Salary`; `GeneralIllness`, `WorkAccident` y `PaidLeave`
     con 2 400 000 ⇒ `2400000`/`Typed`. Afirma `base.ibc`, `base.days == 30` y `base.source`. Falla porque `base` no existe
     (`KeyNotFoundException` de `GetProperty`).
   - GREEN: `AbsenceBaseDto`, `AbsencePreviewDto.Base` y el cálculo en el handler (pasos 1 a 4 del Diseño).
   - **Evidencia:** prueba `PreviewOfAnAbsenceShowsItsBase` (un `[Fact]` aparte, `GeneralIllness` 2026-12-10 a 2026-12-20, sin
     IBC, escena de `NewSceneAsync`) que arma el `HttpRequestMessage` con `JsonContent.Create(body)` y llama a
     `ApiEvidence.WriteAsync("payroll_absence_preview_base.json", request, body, response)` antes de afirmar
     `base = { 3000000, 30, "Salary" }` y `estimatedAmount = 733370`. Deja **`payroll_absence_preview_base.json`** en
     `TestResults/evidencia`, con el contrato `{ prueba, peticion, respuesta }` de `docs/evidencia.md` del plugin (lo arma
     `tests/Shared/ApiEvidence.cs`: sólo cabeceras de contrato, nunca las del stub de auth).
   - Vuelven a correr, filtradas, `PreviewCountsThePayrollDaysAndWhoPays` y `PreviewEstimatesWhatTheQuincenasWouldPay` (CA-9).
2. **Prórroga y tope (CA-3, CA-4).**
   - RED: `PreviewOfAnExtensionShowsTheBaseOfItsChain` (inicial guardada `2026-12-02`–`2026-12-04` con 2 400 000; prórroga
     `2026-12-05`–`2026-12-08` con `extensionOf` y `ibc` 9 000 000 ⇒ `base.ibc == 2400000`, `source == "Typed"`) y
     `PreviewShowsTheBaseCappedAtTwentyFiveSmmlv` (`WorkAccident` `2026-12-02`–`2026-12-04` con 60 000 000 ⇒ `base.ibc ==
     43772625`, `days == 30`, `source == "Typed"`, y `estimatedAmount == 4377263` = 43 772 625 × 3 ÷ 30 redondeado al peso:
     la base mostrada es la del cálculo). Si el paso 1 ya las deja verdes, el RED se documenta con la base cruda (el implementador
     quita temporalmente el `CappedBy` y pega el fallo) para demostrar que la prueba muerde.
   - GREEN: ya cubierto por el paso 1; si falla, corregir la cadena (`AbsenceChain.Heads`) o el capado en el handler.
3. **Nulos (CA-5, CA-6, CA-7).**
   - RED: `PreviewOfATypeThePayrollDoesNotLiquidateHasNoBase` (teoría `UnpaidLeave`, `Maternity`, `Paternity`,
     `2026-12-02`–`2026-12-04` ⇒ `base` es `JsonValueKind.Null`); `PreviewOfAnIllnessThatReachesDay181KeepsItsBase`
     (`2026-12-02`–`2027-05-31` ⇒ `estimatedAmount` nulo y `base == { 3000000, 30, "Salary" }`);
     `PreviewInAYearWithoutLegalValuesHasNoBase` (`2031-03-01`–`2031-03-05` ⇒ 200, `base` y `estimatedAmount` nulos).
   - GREEN: las guardas `IsLiquidated(type, firstDayNumber)` y el `catch` de `LegalParameterMissing` alrededor de la foto de la
     base.
4. **Sin tasas de incapacidad (CA-8).**
   - RED: `ThePreviewOfAGeneralIllnessKeepsItsBaseWithoutItsRates` en `PayrollWithoutIllnessRatesApiTests` (cuerpo `Body("GeneralIllness")`
     ⇒ `estimatedAmount` nulo y `base == { 1750905, 30, "Salary" }`). Muerde si la base se calcula tras `IllnessRates.CompleteAsync`.
   - GREEN: la base usa `LegalOfQuincenaAsync` sin `IllnessRates.CompleteAsync`.
5. **Documento del contrato.** Actualizar la línea «Preview» del spec 2026-12-03 con `base` y remisión a este spec. Commit `docs:`.

Al cerrar el bloque: build de `src/Api` y la clase `PayrollWithoutIllnessRatesApiTests` completa (es chica); de
`PayrollAbsencesApiTests` sólo las filtradas por nombre. El gate lo corre la sesión que cierra la rama.

## 7. Atajos prohibidos

- Devolver la base sin `CappedBy` (la cruda de `BaseAsync`): no es la que usa el cálculo.
- Llamar a `BaseAsync` dos veces (una para el estimado y otra para la respuesta) o copiar la regla de la foto legal en un
  segundo lugar: se extrae `LegalOfQuincenaAsync` y la base se resuelve una vez.
- Una lista nueva de tipos «con base» en el handler: el criterio es `AbsenceSupport.IsLiquidated`.
- Tragar cualquier excepción alrededor de la base (`catch` sin filtro): sólo `LegalParameterMissing` da `null`.
- Redondear otra vez `Ibc` o calcular el valor por día en el backend para la pantalla (el «$X por N días» lo arma el
  frontend con `ibc` y `days`).
- Agregar la base a `AbsenceDto` o a otro endpoint.
- Pruebas tautológicas (esperar `CappedBy(...)` calculado en la prueba): los esperados son literales resueltos a mano
  (3 000 000, 2 400 000, 43 772 625, 1 750 905).
- Evidencia tomada a mano (un `curl` o una captura): sólo la deja la prueba nombrada.
- Datos reales en una captura o un `.json`: sólo datos de seed del harness.

## 8. Lo que queda al criterio del implementador

- El nombre exacto del helper de la foto legal y si `EstimateAsync` recibe el contrato o sólo los salarios.
- Si las filas de las teorías se agrupan distinto o se reutiliza `PreviewEstimatesWhatTheQuincenasWouldPay` sumándole columnas,
  siempre que cada CA quede afirmado con literales.
- La redacción de los `<param>` del DTO (con la nota BFF y el porqué del `null`).
- Si el cálculo de `estimatedAmount` del CA-4 no da 4 377 263 por el redondeo del motor, el esperado se resuelve a mano con la
  fórmula de `AbsencePayRule` (100 % de la base × días ÷ 30, al peso) y se explica en el comentario de la prueba; nunca se copia
  la salida.
