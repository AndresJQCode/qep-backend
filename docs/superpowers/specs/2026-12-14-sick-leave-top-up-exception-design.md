# Nómina: excepción de complemento en una incapacidad común

Fecha: 2026-12-14. Tarjeta: <https://trello.com/c/RiYwbSSD> (472), rebanada 1 de 1. Rama:
`feature/payroll-sick-leave-top-up-exception`. Habilita la tarjeta del frontend <https://trello.com/c/5ytkNK8Z>. Spec previo:
`docs/superpowers/specs/2026-12-13-sick-leave-top-up-design.md` (el complemento por compañía, ya construido). Plan cerrado: el
implementador no decide contrato ni reglas; lo que queda a su criterio está en la última sección.

## 1. Qué y por qué

Hoy el complemento al 100 % de los días 1 y 2 de una incapacidad común sólo se configura por compañía
(`CompanyPayrollSettings.GeneralIllnessTopUp`). Hace falta poder apartarse de esa política en una incapacidad concreta, con un
motivo, sin tocar la configuración de la compañía.

**Pedido literal de la tarjeta** (copia de su descripción):

> **Qué y por qué.** Hoy el complemento al 100 % de los días 1 y 2 sólo se configura por compañía; hace falta apartarse de esa
> política en una incapacidad concreta. Necesidad: https://trello.com/c/Wfkw1Thg. Rebanada 1 de 1.
>
> **Contrato aprobado por el owner (2026-12-14, https://trello.com/c/Wfkw1Thg):**
> - Rutas: `POST` y `PUT …/payroll/companies/{companyId}/employees/{employeeId}/absences`, `GET` de ausencias (lista y detalle
>   del empleado en la quincena) y `POST …/absences/preview`. Permisos sin cambio (`payroll.period.manage` escribe y
>   previsualiza). Ya existen, cambian.
> - Envío: `topUpChoice` (`CompanyPolicy` | `FirstTwoDays` | `None`) y `topUpReason` (texto, máximo 200). Ausentes en el `PUT`:
>   se conserva lo guardado; en el `POST`: `CompanyPolicy`. El preview recibe `topUpChoice`. Con `CompanyPolicy` el motivo se
>   guarda nulo. Propuesto.
> - Respuesta: `AbsenceDto.topUp: { choice, reason, companySetting }`, `null` si no aplica (otro tipo, o prórroga).
>   `AbsencePreviewDto.companyTopUp` (`None` | `FirstTwoDays`, `null` si no aplica). `estimatedAmount` refleja la elección.
>   Propuesto.
> - Errores: 422 `validation.failed` en `errors.topUpReason` (falta con elección distinta de `CompanyPolicy`, o es muy largo) y
>   en `errors.topUpChoice` (valor inválido, o elección explícita en otro tipo de ausencia o en una prórroga). 422
>   `payroll.period.not_editable` y 412 ya existen.
> - Reglas: la elección se toma en la incapacidad inicial y gobierna los días 1 y 2 de toda la cadena (si la inicial dura un
>   día, el día 2 cae en la prórroga y sigue esa elección). Si la incapacidad pasa a ser prórroga o a otro tipo, la elección se
>   borra. Si el día 1 o 2 está en una quincena `Approved` o `Closed`, cambiarla responde `payroll.period.not_editable`.
>   Cambiarla deja desactualizada la quincena liquidada que lea esos días. Nada se recalcula solo. Una explícita se conserva si
>   cambia la política de la compañía.
> - Migración aditiva (dos columnas en ausencias); no borra nada. Las huellas de entrada no cambian para quien no tiene
>   excepción.
> - Lo que no cambia: ajuste por compañía, cálculo del complemento, línea `absence_complement:{absenceId}`, aprobación de
>   solicitudes (crean la ausencia con `CompanyPolicy`), «Mis solicitudes».
> - El motivo es dato de salud: no va a auditoría (sólo nombres de campo), logs, desprendible ni «Mis solicitudes».
>
> **Términos:**
> - **Excepción de complemento** (`topUpChoice`): Decisión propia de una incapacidad común que reemplaza, en sus días 1 y 2, el
>   **Complemento de incapacidad** configurado en la **Compañía**. _Evitar:_ excepción por empleado. nuevo
>
> **Criterios de aceptación:** (abajo, numerados)
>
> **Dónde** (verificado en el código): `Absence`, `AbsenceRequest`/`AbsenceDto`/`AbsencePreview*` (`AbsenceDtos.cs`),
> `AbsenceValidators`, `SaveAbsence`, `AbsenceRegistrar`, `AbsenceReach.Readings` (bloqueo), `AbsenceInputBuilder`
> (`toppedUp`), `PreviewAbsence`, `AbsenceComposer`, `ReviewLeaveRequest` (crea ausencias). Spec previo:
> `docs/superpowers/specs/2026-12-13-sick-leave-top-up-design.md`.
>
> **Fuera de esta rebanada:** nada. **Habilita:** https://trello.com/c/5ytkNK8Z (tarjeta [frontend]). **Decisiones pendientes
> del owner:** ninguna.

Criterios de aceptación (copiados de la tarjeta; el número es el que usa la tabla de cobertura de §6):

- **C1.** Compañía `None` y elección `FirstTwoDays`: la liquidación completa los días 1 y 2.
- **C2.** Compañía `FirstTwoDays` y elección `None`: complemento 0.
- **C3.** Sin elección, la liquidación y la huella son idénticas a las de hoy.
- **C4.** Inicial de un día con prórroga: el día 2 sigue la elección de la inicial.
- **C5.** Elección distinta de `CompanyPolicy` sin motivo: 422 en `errors.topUpReason`.
- **C6.** Con el día 1 o 2 en una quincena aprobada o cerrada, cambiarla responde `payroll.period.not_editable`.
- **C7.** Cambiarla deja desactualizada una quincena liquidada que lea esos días.
- **C8.** Un `PUT` sin los campos conserva lo guardado; pasar a prórroga o a otro tipo borra la elección.
- **C9.** El motivo no aparece en auditoría ni en «Mis solicitudes».

Prototipo: ninguno
Necesidad: https://trello.com/c/Wfkw1Thg
Evidencia: API

Risk: medio. No cambia el cálculo del complemento, la versión del motor ni ninguna huella de quien no tiene excepción, y la
migración es aditiva. Lo delicado es el bloqueo de quincenas aprobadas y la marca de desactualizada: una elección que cambia
sin pasar por ellos pagaría distinto en una quincena aprobada, o dejaría una liquidada sin aviso. Lo acotan las pruebas de
`AbsenceReach`/`AbsenceLocks` y las de integración de §6.

**Números** (los del escenario de `PayrollAbsencesPeriodsApiTests`, verificados en el spec previo: salario 3.000.000, nada
liquidado antes, la base es el salario; un día legal = 3.000.000 × 0,6667 ÷ 30 = 66.670, sobre el piso 1.750.905 ÷ 30):

| Caso | Cuenta | Resultado |
|---|---|---|
| Ausencia 14 al 18 dic, primera quincena (días 1 y 2) | 2 × 66.670 | 133.340 |
| Complemento de los días 1 y 2 | 2 × 100.000 − 133.340 | **66.660** |
| Ausencia 14 al 18 dic, segunda quincena | 333.350 − 133.340 | 200.010 |
| `estimatedAmount` 14 al 18 dic con complemento | 133.340 + 200.010 + 66.660 | **400.010** |
| `estimatedAmount` 14 al 18 dic sin complemento | 133.340 + 200.010 | **333.350** |
| Inicial de un día (15 dic): ausencia / complemento | 66.670 / 100.000 − 66.670 | 66.670 / **33.330** |
| Prórroga 16 al 18 dic: ausencia / complemento del día 2 (16 dic) | 3 × 66.670 / 100.000 − 66.670 | 200.010 / **33.330** |

## 2. Diseño

### Término

Término de la tarjeta, tal cual. `docs/glosario.md` ya tiene **Complemento de incapacidad** («Lo que la empresa paga por
encima del auxilio legal de incapacidad. _Evitar:_ bono de incapacidad.»); el término nuevo es:

- **Excepción de complemento** (`topUpChoice`): Decisión propia de una incapacidad común que reemplaza, en sus días 1 y 2, el
  **Complemento de incapacidad** configurado en la **Compañía**. _Evitar:_ excepción por empleado. nuevo

Nombres en código: el enum `GeneralIllnessTopUpChoice` (`CompanyPolicy`, `FirstTwoDays`, `None`), las propiedades
`Absence.TopUpChoice` y `Absence.TopUpReason`, los campos HTTP `topUpChoice`, `topUpReason`, `topUp` y `companyTopUp`, y las
columnas `payroll.absences.top_up_choice` y `top_up_reason`. Se dice «elección explícita» de `FirstTwoDays` o `None`: la que no
es `CompanyPolicy` (así la usa el contrato en «Una explícita se conserva si cambia la política de la compañía»). La entrada
del glosario la agrega quien cierra la rama, en `develop` (no es parte de esta rama).

### Piezas por capa (módulo Payroll)

| Pieza (término → código) | Capa | Patrón del repo |
|---|---|---|
| Excepción de complemento → enum `GeneralIllnessTopUpChoice` y `GeneralIllnessTopUpChoices.Resolve(this choice, GeneralIllnessTopUp company)` | `Modules.Payroll.Domain` | enum que viaja por nombre, como `GeneralIllnessTopUp`; regla pura de dominio, como `AbsenceChain.CanExtend` |
| `Absence.TopUpChoice`, `Absence.TopUpReason`, `Absence.TopUpApplies(type, extensionOf)` e invariante en `Create`/`Update` | Domain | agregado con invariante defendido en el dominio (`Absence.Ensure`); el 422 por campo lo da el validador |
| `AbsenceInputBuilder`: la incapacidad con día 1 o 2 en la quincena lleva `head.TopUpChoice.Resolve(topUp)` | Application | constructor de entradas del motor (spec previo); el ajuste viaja ya resuelto en `AbsenceInput.TopUp`, sin campo nuevo |
| `AbsenceReading.TopUpChoice` y `AbsenceReach.TopUpStarts(before, after)` | Application, puro | lo que una quincena lee de las ausencias (`AbsenceReach.Readings`) y su alcance |
| `AbsenceLocks` recorre `ReachedStarts(Affected)` ∪ `TopUpStarts` | Application | bloqueo por lectura y marca `MarkOutdated` (spec 2026-12-03, «Períodos») |
| `AbsenceRequest.TopUpChoice`/`TopUpReason`, `AbsencePreviewRequest.TopUpChoice` | Application | cuerpo todo anulable para que el validador responda por campo |
| `AbsenceRequestValidator`, `AbsencePreviewRequestValidator` (`AbsenceShape.ValidateTopUp`) | Application | FluentValidation → 422 `validation.failed` con `errors` |
| `AbsenceWrites.ResolveTopUp(...)` y `AbsenceDraft.TopUpChoice`/`TopUpReason` | Application | lo que comparten alta y edición (`AbsenceWrites`); el registrador compartido con solicitudes (`AbsenceRegistrar`) |
| `CreateAbsenceHandler`, `UpdateAbsenceHandler`: resolver, diff y auditoría por nombres | Application | CQ propio, auditoría por outbox (`PayrollSupport.PublishAudit`) |
| `AbsenceTopUpDto` en `AbsenceDto.TopUp`; `AbsencePreviewDto.CompanyTopUp` | Application | BFF: el motivo de cada campo va en el comentario del DTO |
| `AbsenceComposer` lee la configuración de la compañía una vez | Application | composer que arma el DTO al leer |
| `PreviewAbsenceHandler` resuelve la elección y llena `companyTopUp` | Application | misma regla que la liquidación (`AbsencePayRule.TopUp`, sin fórmula propia) |
| Columnas `top_up_choice` (default `'CompanyPolicy'`, `CHECK`) y `top_up_reason` (200) + migración `AddAbsenceTopUpChoice` | Infrastructure | `HasConversion<string>().HasMaxLength(32).HasDefaultValue(...)` e `In<TEnum>`, como `general_illness_top_up` |

### Cómo funciona

1. **Qué guarda la ausencia.** `TopUpChoice` (por defecto `CompanyPolicy`) y `TopUpReason` (nulo con `CompanyPolicy`; con
   una elección explícita, el texto del motivo). Invariante del dominio: una elección explícita sólo cabe si
   `Absence.TopUpApplies(type, extensionOf)` (`type == GeneralIllness && extensionOf is null`); si no, `ArgumentException`
   (el validador ya respondió 422 antes; esto sólo defiende el invariante, como `Ensure`). Con `CompanyPolicy` el motivo se
   guarda nulo aunque venga; con una explícita, un motivo nulo o en blanco es `ArgumentException`.
2. **Qué envía la pantalla y cómo se resuelve** (`AbsenceWrites.ResolveTopUp(request, type, extensionOf, saved)`):
   - `topUpChoice` presente → esa elección; el motivo es `topUpReason` si la elección es explícita, nulo si es `CompanyPolicy`.
   - `topUpChoice` ausente (o `null`) en el `POST` (`saved` nulo) → `CompanyPolicy`, motivo nulo.
   - `topUpChoice` ausente en el `PUT` → si `TopUpApplies(type, extensionOf)` con el tipo y la cadena **nuevos**, se conservan
     la elección y el motivo guardados; si no (pasó a prórroga o a otro tipo), `CompanyPolicy` y motivo nulo: la elección se
     borra.
   - La elección y el motivo viajan como un par: un `topUpReason` sin `topUpChoice` no cambia nada (igual que con
     `CompanyPolicy`, el contrato ya ignora el motivo cuando no hay elección explícita).
3. **Validación** (`AbsenceShape.ValidateTopUp`, en los dos validadores; claves `topUpChoice` y `topUpReason`):
   - `topUpChoice` no nulo y no es un nombre de `GeneralIllnessTopUpChoice` (`EnumNames.TryParse`, exacto) →
     `errors.topUpChoice` «Elige una opción válida para el complemento (CompanyPolicy, FirstTwoDays o None).».
   - `topUpChoice` explícito con un `type` válido distinto de `GeneralIllness`, o con `extensionOf` no nulo →
     `errors.topUpChoice` «Esta ausencia sigue el complemento de la empresa: no admite otra elección.». El mensaje no nombra
     el tipo (D-16: nada de salud en mensajes).
   - Sólo en `AbsenceRequestValidator`: `topUpChoice` explícito y `topUpReason` nulo o en blanco → `errors.topUpReason`
     «Escribe el motivo de la excepción.»; `topUpReason` de más de 200 caracteres → «El motivo no puede pasar de 200
     caracteres. No escribas diagnósticos.»; con `\0` → «El motivo no puede llevar caracteres de control.» (mismo criterio
     que `ValidateNotes`; ver «Desviaciones» en el reporte de cierre). Los mensajes nunca repiten el texto recibido.
4. **Quién lleva el complemento al liquidar (`AbsenceInputBuilder`).** Sin cambiar `BuildAsync` ni la condición `toppedUp`
   (el día 1 o 2 de la cadena cae en la quincena), el valor deja de ser el de la compañía a secas:
   `toppedUp ? head.TopUpChoice.Resolve(topUp) : GeneralIllnessTopUp.None`, con `head = byId[heads[absence.Id]]` (ya está
   calculado en el método). `Resolve`: `CompanyPolicy → company`, `FirstTwoDays → FirstTwoDays`, `None → None`. Así:
   - la elección de la inicial gobierna también el día 2 cuando cae en la prórroga (C4);
   - `AbsenceInput.TopUp` sigue siendo un `GeneralIllnessTopUp`: con `CompanyPolicy` la entrada, y por tanto la huella, es
     idéntica a la de hoy (C3); `InputFingerprint` y `AbsencePayRule` no se tocan;
   - el motor no cambia de regla: `PayrollEngine.Version` no sube (R-26 pide subirla sólo con un cambio de regla).
5. **Qué lee una quincena (`AbsenceReach.Readings`).** `AbsenceReading` gana `GeneralIllnessTopUpChoice? TopUpChoice = null`
   al final. Vale `head.TopUpChoice` sólo si la ausencia es `GeneralIllness` y su día 1 o 2 cae en
   `[periodStart, periodEnd]`: con `first = Max(from, periodStart)`, `first <= to && offsets[id] + (first − StartDate) + 1 <= 2`
   (la misma cuenta que el builder). En cualquier otro caso, `null`. Se guarda la elección, no la resuelta: cambiarla
   bloquea aunque coincida con la política de la compañía (C6 dice «cambiarla»).
6. **Qué quincenas alcanza un cambio de elección (`AbsenceReach.TopUpStarts`).** `Affected`/`SameData` no cambian: incluir
   la elección en `SameData` marcaría desactualizado todo el alcance de la cadena, también quincenas que no leen los días 1
   y 2. `TopUpStarts(before, after)` devuelve, por cada id presente en las dos listas cuya `TopUpChoice` cambió, el inicio de
   la quincena de cada día con ordinal 1 o 2 de su cadena (los eslabones de `AbsenceChain.WithDescendants` con sus `Offsets`),
   en las dos listas. Una ausencia nueva o quitada ya está en `Affected`. Un cambio de sólo el motivo no alcanza nada (como
   las notas).
7. **Bloqueo y marca (`AbsenceLocks`).** `EnsureUnlockedAsync` y `MarkReachedOutdatedAsync` recorren
   `ReachedStarts(Affected(before, after))` ∪ `TopUpStarts(before, after)`. En una `Approved` o `Closed` las lecturas de §2.5
   difieren → 422 `payroll.period.not_editable` (C6). En una `Liquidated` o `Reopened` → `MarkOutdated` (C7). La quincena
   que no lee esos días no se marca. Nada se recalcula: la huella da `sourceChanged` porque la entrada del builder cambió.
8. **Respuesta.** `AbsenceDto` gana `AbsenceTopUpDto? TopUp` al final: `{ choice, reason, companySetting }`, con
   `companySetting` = `GeneralIllnessTopUp` de la compañía por nombre (`None` si no hay configuración guardada). `null` si
   `!Absence.TopUpApplies(type, extensionOf)`. `AbsenceComposer` recibe `ICompanyPayrollSettingsRepository` y lee la
   configuración una vez por `ToDtosAsync`. `PeriodAbsenceDto` (lista del período) no cambia: no lleva datos de salud.
   Comentario BFF del DTO: la pantalla muestra «según la empresa: …» y el motivo sin otra petición, y sin saber que una
   prórroga sigue a su inicial.
9. **Previsualización.** `AbsencePreviewRequest` gana `string? TopUpChoice = null` al final. La elección del candidato:
   - si es prórroga (`extensionOf` no nulo), la de su inicial en `all` (`AbsenceChain.Heads(all)`);
   - si no, `topUpChoice` del cuerpo; si viene ausente y hay `AbsenceId`, la guardada de esa ausencia (leída **antes** de
     quitarla de `existing`); si no, `CompanyPolicy`.
   `topUp = type == GeneralIllness ? choice.Resolve(companySetting) : None` reemplaza al cálculo de hoy (líneas 144-148 de
   `PreviewAbsence.cs`) y sigue entrando a `AbsencePayRule.TopUp` como ahora. `AbsencePreviewDto` gana
   `string? CompanyTopUp` al final: el nombre del ajuste de la compañía si `TopUpApplies(type, extensionOf)`, `null` si no.
10. **Auditoría.** `UpdateAbsenceHandler`: `PayrollSupport.Diff(changed, "topUpChoice", ...)` y
    `Diff(changed, "topUpReason", ...)`: sólo nombres. `CreateAbsenceHandler`: `AbsenceWrites.CreatedFields` más
    `topUpChoice` y `topUpReason` si la elección es explícita. `ReviewLeaveRequest` no cambia: `AbsenceDraft` termina con
    `TopUpChoice = CompanyPolicy, TopUpReason = null` por defecto, y la aprobación sigue creando la ausencia con
    `CompanyPolicy`. Nada se escribe en logs.
11. **`UpdateAbsenceHandler`, edición de sólo la elección o el motivo.** Entra por la rama `onlyNotes` (renombrarla
    `onlyText` o dejar el nombre y actualizar el comentario: «sólo notas, elección o motivo»): no relee contrato ni solapes,
    pero sí bloqueo y marca, que reciben `today` y `after` con la elección nueva.

### Alternativas descartadas

- **Camino corto: resolver la excepción dentro del motor o en `EngineSettings`.** Cambia la huella de toda la compañía y
  saca la decisión del constructor de entradas, contra el spec previo («viaja en cada `AbsenceInput`»).
- **Un campo nuevo en `AbsenceInput` (elección + ajuste de la compañía).** Cambia la huella de todas las incapacidades que
  hoy liquidan; resolver antes de la entrada deja `AbsenceInput.TopUp` igual para quien no tiene excepción (C3).
- **Copiar la elección en cada eslabón de la cadena.** Duplica el dato y obliga a sincronizarlo al prorrogar; la inicial ya
  se encuentra con `AbsenceChain.Heads`.
- **Meter la elección en `AbsenceReach.SameData`.** Marca desactualizadas todas las quincenas de la cadena, también las que
  no leen los días 1 y 2 (§2.6).
- **Una ruta aparte (`PUT …/absences/{id}/top-up`).** El contrato aprobado usa las rutas que ya existen.
- **Un `CHECK` de base que cruce `top_up_choice` con `type` y `extension_of`.** Un pod viejo que cambia el tipo de una
  ausencia con elección explícita durante el rollout respondería 500; el invariante va en el dominio y el builder ignora la
  elección en otro tipo.
- **Subir `PayrollEngine.Version`.** No cambia ninguna regla del motor, sólo qué ajuste recibe.
- **Validar «motivo obligatorio» en el handler contra lo guardado.** El contrato liga el motivo a la elección del cuerpo; en
  el validador alcanza y no hace falta un 422 armado a mano.

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
|---|---|
| Enum `GeneralIllnessTopUpChoice` | `src/Modules/Payroll/Modules.Payroll.Domain/GeneralIllnessTopUp.cs` |
| Regla pura `Resolve` / `TopUpApplies` | `src/Modules/Payroll/Modules.Payroll.Domain/AbsenceChain.cs` (`CanExtend`) |
| Invariante en `Create`/`Update` y normalizar el texto | `src/Modules/Payroll/Modules.Payroll.Domain/Absence.cs` (`Ensure`, `NormalizeNotes`) |
| Parámetro opcional al final que no rompe a los llamadores | `src/Modules/Payroll/Modules.Payroll.Domain/Engine/AbsenceInput.cs` (`TopUp = None`), `AbsencePreviewRequest.AbsenceId = null` en `AbsenceDtos.cs` |
| Columna con default y `CHECK` | `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/PayrollDbContext.cs` (líneas 130-146, `general_illness_top_up`) |
| Migración aditiva | `src/Modules/Payroll/Modules.Payroll.Infrastructure/Persistence/Migrations/20261213205217_AddGeneralIllnessTopUp.cs` |
| Validador condicional por campo | `src/Modules/Payroll/Modules.Payroll.Application/PayrollRequestValidators.cs` (líneas 63-82, `.When(...)` por tipo de concepto) y `AbsenceShape.ValidateNotes` en `AbsenceValidators.cs` |
| Campo del `PUT` que ausente conserva lo guardado | `src/Modules/Payroll/Modules.Payroll.Application/UpdatePayrollSettings.cs` (líneas 51-53) |
| Diff y auditoría por nombres | `src/Modules/Payroll/Modules.Payroll.Application/SaveAbsence.cs` (líneas 147-152) |
| Leer la configuración de la compañía en un handler de ausencias | `src/Modules/Payroll/Modules.Payroll.Application/PreviewAbsence.cs` (líneas 144-148) |
| El builder decide qué ausencia lleva el ajuste | `src/Modules/Payroll/Modules.Payroll.Application/AbsenceInputBuilder.cs` (líneas 85-99) |
| Lo que una quincena lee y su alcance | `src/Modules/Payroll/Modules.Payroll.Application/AbsenceReach.cs` (`Readings`, `Affected`) |
| Pruebas puras de alcance y bloqueo | `tests/Modules/Payroll/Modules.Payroll.UnitTests/AbsenceReachTests.cs`, `AbsenceLocksTests.cs` |
| Prueba del builder | `tests/Modules/Payroll/Modules.Payroll.UnitTests/AbsenceInputBuilderTests.cs` (`TheTopUpReachesOnlyAGeneralIllnessWithDayOneOrTwoInTheQuincena`) |
| Pruebas del validador | `tests/Modules/Payroll/Modules.Payroll.UnitTests/AbsenceValidatorsTests.cs` |
| Persistencia y `CHECK` | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollPersistenceTests.cs` (`AnAbsenceOnAPendingRequestViolatesTheCheck`, `NewAbsenceOf`, `AddAsync`) |
| Integración de ausencias y auditoría sin datos de salud | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollAbsencesApiTests.cs` (`TheAuditNamesFieldsButNeverTheTypeOrTheNotes`, `AuditFieldsAsync`, `ThePreviewIncludesTheTopUp`, `SaveTopUpAsync`) |
| Integración de liquidación, desactualizada y bloqueo | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollAbsencesPeriodsApiTests.cs` (`TheTopUpOutdatesALiquidatedQuincenaWithDaysOneAndTwo`, `EditingAnOldLinkOutdatesTheQuincenasItsExtensionReaches`, `OnlyTheNotesOfAnAbsenceInAnApprovedQuincenaCanChange`, `AClosedQuincenaAlsoRejectsWhatItReads`, `SaveRowAsync`, `ComplementLines`) |
| «Mis solicitudes», auditoría y fallos sin datos de salud | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollLeaveAttachmentsApiTests.cs` (`ApprovingAnIllnessRegistersTheAbsence`, `TheAuditAndTheFailuresNeverCarryTheTypeTheNotesOrTheFile`, `MineAsync`, `TenantTextsAsync`) |
| Evidencia de API | `tests/Shared/ApiEvidence.cs`, usado en `PayrollAbsencesApiTests.PreviewOfAnAbsenceShowsItsBase` |

## 4. Reglas del repo que aplican

- `CLAUDE.md` § Reglas duras: **el `Up` de una migración nunca borra datos.** Esta agrega dos columnas (una con default
  `'CompanyPolicy'`, otra nula) y un `CHECK` que las filas de hoy cumplen; el `Down` quita el `CHECK` y las columnas. Antes del
  merge se revisa el `Up` y se le informa al owner.
- `CLAUDE.md` § Reglas duras: TDD con RED y GREEN literales; no inventar (campos, códigos y rutas son los del contrato);
  commits con `Session:` y `Co-Authored-By:`.
- `CLAUDE.md` § Convenciones: **BFF** (el motivo de `topUp` y `companyTopUp` en el comentario del DTO); **los enums viajan
  con su nombre** (`choice`, `companySetting`, `companyTopUp`); **validador de FluentValidation aunque el dominio valide**,
  para que el 422 traiga `errors.topUpChoice`/`errors.topUpReason`; ningún status armado a mano; aislamiento de tenant doble
  sin cambio (mismas rutas, mismas políticas y `PayrollAuthorization`); **auditoría en la misma transacción** por outbox
  (`IPayrollAuditPublisher`) con **sólo nombres de campo**, nunca el motivo ni el tipo.
- `CLAUDE.md` § Gotchas: **editar los `.cs` con la herramienta de edición, nunca con `Get-Content`/`Set-Content`/`Out-File`**
  (los mensajes llevan tildes); un subagente en worktree usa rutas absolutas del worktree y `Set-Location` en cada llamada.
- `.claude/rules/build-y-despliegue.md`: migración expand/contract; ésta es **aditiva** (los pods viejos no escriben las
  columnas y el default las llena). Se genera con
  `dotnet ef migrations add AddAbsenceTopUpChoice --project src/Modules/Payroll/Modules.Payroll.Infrastructure --context PayrollDbContext -o Persistence/Migrations`.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica nueva con unitarias; Postgres sólo para lo que toca la base;
  integración filtrada por nombre; motor Kiri.
- `.claude/rules/sql-entre-modulos.md`: revisado. `payroll.absences` sólo aparece fuera de Payroll por su FK a compañías
  (`CompanyUsageChecker`, `CompaniesTenantDataPurger`) y en el purgador por `tenant_id`; nadie lee las columnas nuevas por
  nombre. Nada que tocar.
- `.claude/rules/rrhh.md`: no aplica (cubre empleados, contratos y sus PDF de Hr, no ausencias de nómina).
- Spec 2026-12-03 (D-16): nada de salud en etiquetas, logs, auditoría ni mensajes. El motivo cuenta como dato de salud
  (contrato): sólo en `AbsenceDto.topUp.reason`, que lee quien tiene `payroll.period.read`, igual que `notes`.

## 5. Archivos

Producción (todo bajo `src/Modules/Payroll/`):

| Archivo | Responsabilidad |
|---|---|
| `Modules.Payroll.Domain/GeneralIllnessTopUpChoice.cs` (nuevo) | enum `CompanyPolicy`, `FirstTwoDays`, `None` y `GeneralIllnessTopUpChoices.Resolve` |
| `Modules.Payroll.Domain/Absence.cs` | `TopUpChoice`, `TopUpReason`, `MaxTopUpReasonLength = 200`, `TopUpApplies`, invariante; `Create(..., now, topUpChoice = CompanyPolicy, topUpReason = null)`; `Update(..., notes, topUpChoice, topUpReason, now)` |
| `Modules.Payroll.Application/AbsenceDtos.cs` | `AbsenceRequest.TopUpChoice`/`TopUpReason`, `AbsencePreviewRequest.TopUpChoice`, `AbsenceTopUpDto`, `AbsenceDto.TopUp`, `AbsencePreviewDto.CompanyTopUp`, con el porqué en los comentarios |
| `Modules.Payroll.Application/AbsenceValidators.cs` | `AbsenceShape.ValidateTopUp` en los dos validadores |
| `Modules.Payroll.Application/SaveAbsence.cs` | `AbsenceWrites.ResolveTopUp`; alta y edición pasan la elección, diff y auditoría por nombres |
| `Modules.Payroll.Application/AbsenceRegistrar.cs` | `AbsenceDraft` gana `TopUpChoice`/`TopUpReason` con default; `Absence.Create` los recibe |
| `Modules.Payroll.Application/AbsenceInputBuilder.cs` | `head.TopUpChoice.Resolve(topUp)` en lugar de `topUp` |
| `Modules.Payroll.Application/AbsenceReach.cs` | `AbsenceReading.TopUpChoice`, `TopUpStarts` |
| `Modules.Payroll.Application/AbsenceLocks.cs` | une `TopUpStarts` al alcance en los dos métodos |
| `Modules.Payroll.Application/AbsenceComposer.cs` | `ICompanyPayrollSettingsRepository`; arma `AbsenceTopUpDto` |
| `Modules.Payroll.Application/PreviewAbsence.cs` | elección del candidato, `topUp` resuelto y `CompanyTopUp` |
| `Modules.Payroll.Infrastructure/Persistence/PayrollDbContext.cs` | columnas `top_up_choice`, `top_up_reason` y `CK_absences_top_up_choice` |
| `Modules.Payroll.Infrastructure/Persistence/Migrations/<ts>_AddAbsenceTopUpChoice.cs` (+ `.Designer.cs`, snapshot) | `AddColumn` × 2 y `AddCheckConstraint`; `Down` los quita |

`ReviewLeaveRequest.cs`, `InputFingerprint.cs`, `AbsencePayRule.cs`, `PayrollEngine.cs` y `LiquidationPlanner.cs` **no** cambian.
`AbsenceComposer` se registra con `AddScoped<AbsenceComposer>()` (`src/Bootstrapper/Registration/PayrollRegistration.cs`,
línea 155): el repositorio nuevo del constructor se resuelve solo y ese archivo no cambia.

Pruebas:

| Archivo | Responsabilidad |
|---|---|
| `tests/Modules/Payroll/Modules.Payroll.UnitTests/AbsenceTestData.cs` | `Make(..., GeneralIllnessTopUpChoice topUpChoice = CompanyPolicy, string? topUpReason = null)` |
| `tests/Modules/Payroll/Modules.Payroll.UnitTests/AbsenceTests.cs` | D1 a D3 |
| `tests/Modules/Payroll/Modules.Payroll.UnitTests/AbsenceInputBuilderTests.cs` | B2 y B3 |
| `tests/Modules/Payroll/Modules.Payroll.UnitTests/AbsenceReachTests.cs` | R1 a R4 |
| `tests/Modules/Payroll/Modules.Payroll.UnitTests/AbsenceLocksTests.cs` | L1 y L2 |
| `tests/Modules/Payroll/Modules.Payroll.UnitTests/AbsenceValidatorsTests.cs` | V1 a V3 |
| `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollPersistenceTests.cs` | S1 y S2 |
| `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollAbsencesApiTests.cs` | A1 a A5 y P1 a P3 (A2, A4 y P1 dejan evidencia) |
| `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollAbsencesPeriodsApiTests.cs` | I1 a I5 (I1 e I5 dejan evidencia) |
| `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/PayrollLeaveAttachmentsApiTests.cs` | M1 |

Los llamadores de `Absence.Create` en pruebas (`SaveRowAsync` de las dos clases de integración, `PayrollPersistenceTests`,
`AbsenceLocksTests`, `AbsenceTestData`) siguen compilando sin editarse: los parámetros nuevos de `Create` van después de `now`
con default.

## 6. Pasos

Dos bloques, un implementador cada uno; cada paso es un commit. RED de compilación: la evidencia es la salida del build. La
integración corre filtrada por nombre (`--filter "FullyQualifiedName~<Prueba>"`); el gate lo corre quien cierra la rama. Los
motivos de las pruebas son datos de seed sin diagnóstico: «Política interna de prueba» y «Motivo reservado de prueba».

### Bloque 1 — dominio, builder, alcance y validador (sólo unitarias)

**Paso 1. La elección en la ausencia.** `feat(payroll): store the top-up choice on an absence`

Primero, en `AbsenceTests` (RED por compilación):

- **D1 `ANewAbsenceFollowsTheCompanyPolicy`**: `Make("2026-12-14", "2026-12-18")` → `TopUpChoice == CompanyPolicy`,
  `TopUpReason` nulo.
- **D2 `AnExplicitChoiceNeedsAnInitialGeneralIllnessAndAReason`** (`[Theory]`): `FirstTwoDays` con motivo en una
  `GeneralIllness` inicial se guarda tal cual; con `WorkAccident`, con `extensionOf` y con motivo `"  "` lanza
  `ArgumentException`; `CompanyPolicy` con motivo `"x"` guarda motivo nulo.
- **D3 `UpdateReplacesTheChoiceAndRaisesTheVersion`**: `Update(..., FirstTwoDays, "Política interna de prueba", now)` deja la
  elección, el motivo y `Version` 2; un segundo `Update` con `CompanyPolicy` y motivo deja motivo nulo y `Version` 3.

Cambio: `GeneralIllnessTopUpChoice.cs` (enum y `Resolve`), propiedades, `TopUpApplies` e invariante en `Absence`;
`AbsenceTestData.Make` con los dos parámetros opcionales; `UpdateAbsenceHandler` pasa `found.TopUpChoice, found.TopUpReason`
por ahora (el paso 6 lo reemplaza) para que compile. GREEN: `dotnet test tests/Modules/Payroll/Modules.Payroll.UnitTests`.

**Paso 2. La elección de la inicial gobierna los días 1 y 2.** `feat(payroll): resolve the top-up from the initial absence's choice`

Primero, en `AbsenceInputBuilderTests` (RED: el builder ignora la elección):

- **B2 `TheChoiceOfTheAbsenceReplacesTheCompanysSetting`** (`[Theory]`), quincena 1-15 nov, `GeneralIllness` 6-15 nov:

  | Compañía | Elección | `TopUp` esperado |
  |---|---|---|
  | `None` | `FirstTwoDays` | `FirstTwoDays` |
  | `FirstTwoDays` | `None` | `None` |
  | `FirstTwoDays` | `CompanyPolicy` | `FirstTwoDays` |
  | `None` | `CompanyPolicy` | `None` |

- **B3 `AOneDayInitialsChoiceGovernsDayTwoInItsExtension`** (`[Theory]`): inicial 15-15 nov y prórroga 16-18 nov, quincena
  16-30 nov. Compañía `None` e inicial `FirstTwoDays` → la prórroga lleva `FirstTwoDays`; compañía `FirstTwoDays` e inicial
  `None` → `None`.

`TheTopUpReachesOnlyAGeneralIllnessWithDayOneOrTwoInTheQuincena` y el resto del archivo pasan **sin editarse** (C3).
Cambio: `toppedUp ? head.TopUpChoice.Resolve(topUp) : GeneralIllnessTopUp.None`. GREEN: el proyecto de unitarias, con
`InputFingerprintTests` y `AbsenceGoldenTests` sin editar.

**Paso 3. Bloqueo y marca por la elección.** `feat(payroll): lock and outdate the quincenas of days one and two on a choice change`

Primero (RED por compilación y por aserción):

- **R1 `TheReadingCarriesTheChoiceOnlyWhereDayOneOrTwoFalls`** (`AbsenceReachTests`): `GeneralIllness` 14-18 dic con
  `FirstTwoDays`: en `Readings(..., 2026-12-01, 2026-12-15)` su lectura trae `TopUpChoice == FirstTwoDays`; en
  `Readings(..., 2026-12-16, 2026-12-31)`, `null`. Una `WorkAccident` 14-18 dic trae `null` en las dos.
- **R2 `AnExtensionReadsTheChoiceOfItsInitialOnDayTwo`**: inicial 15-15 dic (`None`) y prórroga 16-18 dic: la lectura de la
  prórroga en la segunda quincena trae `None`.
- **R3 `AChoiceChangeReachesOnlyTheQuincenasOfDaysOneAndTwo`**: 14-18 dic `CompanyPolicy` → `FirstTwoDays`:
  `TopUpStarts` = [2026-12-01] y `Affected` vacío. Inicial 15-15 dic con prórroga 16-18 dic: [2026-12-01, 2026-12-16].
- **R4 `AReasonOnlyChangeReachesNothing`**: misma elección, otro motivo → `TopUpStarts` y `Affected` vacíos.
- **L1 `AChoiceChangeOnAnApprovedQuincenaOfDayOneIsNotEditable`** (`AbsenceLocksTests`, `[Theory]` `Approved`/`Closed`):
  `EnsureUnlockedAsync(before: [14-18 dic CompanyPolicy], after: [mismo con FirstTwoDays])` lanza
  `PayrollErrorCodes.PeriodNotEditable`; con sólo el motivo cambiado, pasa.
- **L2 `AChoiceChangeOutdatesOnlyTheLiquidatedQuincenaOfDaysOneAndTwo`**: con un fake de períodos que devuelve la primera y
  la segunda quincena de diciembre `Liquidated`, cambiar la elección de la inicial 14-15 dic (con prórroga 16-18 dic) deja
  `Outdated` la primera y no la segunda.

Cambio: `AbsenceReading.TopUpChoice` (último, `= null`), su cálculo en `Readings`, `TopUpStarts` y la unión en
`AbsenceLocks`. Los casos que ya están en `AbsenceReachTests` y `AbsenceLocksTests` pasan sin editarse. GREEN: unitarias.

**Paso 4. El cuerpo y su validador.** `feat(payroll): validate the top-up choice and reason of an absence`

Primero, en `AbsenceValidatorsTests` (RED por compilación):

- **V1 `TheChoiceMustBeAKnownNameAndOnlyFitsAnInitialGeneralIllness`** (`[Theory]`): `null`, `"CompanyPolicy"` en cualquier
  tipo y `"FirstTwoDays"`/`"None"` con motivo en una `GeneralIllness` sin `extensionOf` pasan; `"Always"`, `"firstTwoDays"`,
  `"FirstTwoDays"` en `WorkAccident` y `"None"` con `extensionOf` fallan en `TopUpChoice`. Lo mismo con
  `AbsencePreviewRequestValidator` (sin motivo).
- **V2 `AnExplicitChoiceNeedsAReasonOfAtMost200Characters`** (`[Theory]`): `FirstTwoDays` sin motivo, con `"   "`, con 201
  caracteres y con `"a\0b"` fallan en `TopUpReason`; con 200, pasa. `CompanyPolicy` sin motivo pasa.
- **V3 `TheMessagesNeverRepeatTheReasonNorNameTheType`**: con motivo de 201 `"Motivo reservado de prueba…"`, ningún mensaje
  contiene `"Motivo reservado"`, `"incapacidad"` ni `"GeneralIllness"`.

Cambio: `AbsenceRequest` (`string? TopUpChoice = null, string? TopUpReason = null` al final), `AbsencePreviewRequest`
(`string? TopUpChoice = null` al final) y `AbsenceShape.ValidateTopUp` con los textos de §2.3. GREEN: unitarias.

Revisión del bloque 1 (una sola) antes de seguir.

### Bloque 2 — persistencia, handlers, respuesta, preview y liquidación (con integración)

**Paso 5. Las columnas.** `feat(payroll): persist the top-up choice of an absence`

Primero, en `PayrollPersistenceTests` (RED: la columna no existe):

- **S1 `AnAbsenceKeepsItsTopUpChoiceAndReason`**: una ausencia con `FirstTwoDays` y «Política interna de prueba» se lee
  igual; una creada sin elección se lee `CompanyPolicy` y motivo nulo.
- **S2 `AnUnknownTopUpChoiceViolatesTheCheck`**: un `UPDATE payroll.absences SET top_up_choice = 'Always'` crudo falla con
  `CK_absences_top_up_choice` (como `AnAbsenceOnAPendingRequestViolatesTheCheck`).

Cambio: `PayrollDbContext.ConfigureAbsence` (`top_up_choice`: `HasConversion<string>().HasMaxLength(32)
.HasDefaultValue(GeneralIllnessTopUpChoice.CompanyPolicy)`; `top_up_reason`: `HasMaxLength(Absence.MaxTopUpReasonLength)`;
`table.HasCheckConstraint("CK_absences_top_up_choice", In<GeneralIllnessTopUpChoice>("top_up_choice"))`) y la migración con
el comando de §4. **Antes de commitear**, revisar el `Up`: sólo `AddColumn` × 2 y `AddCheckConstraint`, sin `DropColumn`,
`AlterColumn`, `Sql`, `DeleteData` ni `UpdateData`
(`Select-String -Path <ruta>\*_AddAbsenceTopUpChoice.cs -Pattern 'Drop|Alter|Sql\(|Delete|Update'` sólo debe encontrar el
`Down`). GREEN: S1 y S2 filtradas.

**Paso 6. Guardar, responder y auditar.** `feat(payroll): save and return the top-up choice of an absence`

Primero, en `PayrollAbsencesApiTests` (RED: el cuerpo no trae `topUp`):

- **A1 `TheTopUpFollowsTheCompanyUntilChosenAndIsNullWhereItDoesNotApply`**: alta 14-18 dic sin campos → `topUp` =
  `{ choice: "CompanyPolicy", reason: null, companySetting: "None" }`; una `WorkAccident` 02-04 dic y una prórroga de la
  primera (21-22 dic) → `topUp` nulo. Tras `SaveTopUpAsync`, el `GET` de la lista da `companySetting: "FirstTwoDays"`.
- **A2 `ThePutSavesAnExplicitChoiceThatSurvivesTheCompanyPolicy`**: `PUT` de la 14-18 dic con `topUpChoice: "None"` y
  «Política interna de prueba» → 200, `topUp.choice` `None`, `reason` el texto, `version` 2. `SaveTopUpAsync` después: la
  lista sigue con `None` y `companySetting: "FirstTwoDays"`. Deja **`PayrollAbsences_put_top_up_choice.json`** (petición y
  respuesta del `PUT`) con `ApiEvidence.WriteAsync`.
- **A3 `APutWithoutTheFieldsKeepsTheChoiceAndChangingTypeOrChainClearsIt`** (C8): alta con `FirstTwoDays` y motivo; `PUT` que
  sólo mueve `endDate` sin los campos → conserva elección y motivo; `PUT` a `WorkAccident` sin los campos → `topUp` nulo; `PUT`
  de vuelta a `GeneralIllness` → `CompanyPolicy` y motivo nulo. Otra: inicial 02-04 dic y una segunda 08-09 dic con
  `FirstTwoDays`; `PUT` de la segunda con `extensionOf` de la primera, sin los campos → `topUp` nulo; `PUT` sin `extensionOf`
  → `CompanyPolicy`.
- **A4 `AWrongChoiceOrReasonIs422OnItsField`** (C5): `FirstTwoDays` sin motivo → 422 `validation.failed` con
  `errors.topUpReason`; motivo de 201 → `errors.topUpReason`; `"Always"` → `errors.topUpChoice`; `FirstTwoDays` en
  `WorkAccident` → `errors.topUpChoice`; `FirstTwoDays` con `extensionOf` → `errors.topUpChoice`. Deja
  **`PayrollAbsences_put_top_up_without_reason_422.json`** (el primero).
- **A5 `TheAuditNamesTheChoiceButNeverTheReason`** (C9): alta con `FirstTwoDays` y «Motivo reservado de prueba», `PUT` a
  `None` con otro motivo; `AuditFieldsAsync` → las dos filas nombran `"topUpChoice"` y `"topUpReason"` y ninguna contiene
  `"Motivo reservado"`, `"FirstTwoDays"` ni `"None"`.

`TheAuditNamesFieldsButNeverTheTypeOrTheNotes`, `UpdateChangesTheAbsenceAndAnswersTheList` y las demás del archivo pasan sin
editarse. Cambio: `AbsenceWrites.ResolveTopUp`, `AbsenceDraft`, `AbsenceRegistrar`, los dos handlers (§2.2, §2.10, §2.11),
`AbsenceTopUpDto`, `AbsenceDto.TopUp` y `AbsenceComposer`. GREEN: A1 a A5 filtradas.

**Paso 7. La previsualización.** `feat(payroll): preview the top-up choice of an absence`

Primero, en `PayrollAbsencesApiTests` (RED: el preview ignora `topUpChoice`):

- **P1 `ThePreviewFollowsTheChoice`** (C1, C2 en el preview): compañía `None`, preview 14-18 dic con `FirstTwoDays` →
  `estimatedAmount` **400.010** y `companyTopUp: "None"`. Tras `SaveTopUpAsync`, con `None` → **333.350** y
  `companyTopUp: "FirstTwoDays"`; sin el campo → 400.010. Deja **`PayrollAbsences_preview_top_up_choice.json`** (la
  primera).
- **P2 `ThePreviewOfASavedAbsenceKeepsItsChoiceWhenTheFieldIsAbsent`**: guardada 14-18 dic con `FirstTwoDays`, compañía
  `None`; preview con su `absenceId` y sin `topUpChoice` → 400.010.
- **P3 `ThePreviewOfAnExtensionFollowsItsInitial`**: inicial 15-15 dic guardada con `FirstTwoDays`, compañía `None`; preview
  de la prórroga 16-18 dic → `companyTopUp` nulo y `estimatedAmount` **233.340** (200.010 + 33.330); con `topUpChoice:
  "None"` → 422 `errors.topUpChoice`.

Cambio: `PreviewAbsenceHandler` (§2.9) y `AbsencePreviewDto.CompanyTopUp`. `ThePreviewIncludesTheTopUp` y las demás pruebas de
preview pasan sin editarse. GREEN: P1 a P3 filtradas.

**Paso 8. Liquidación, bloqueo y «Mis solicitudes» de punta a punta.** `test(payroll): liquidate, lock and outdate by the top-up choice`

Primero, en `PayrollAbsencesPeriodsApiTests` (con los pasos 1 a 7 hechos, estas pruebas deberían pasar a la primera; si
alguna falla, el arreglo va en la pieza del paso que corresponde, nunca en el handler de liquidar):

- **I1 `ACompanyWithoutTopUpCompletesDaysOneAndTwoWhenTheAbsenceChoosesIt`** (C1): compañía sin configuración, alta 14-18
  dic con `FirstTwoDays` y motivo, liquidar la primera → una línea `absence_complement:{id}` de **66.660**,
  `AbsenceAmount` 133.340 y `summary.absencePay` 200.000. Deja **`PayrollLiquidation_top_up_choice_line.json`** con el
  `GET …/periods/{periodId}/employees/{employeeId}`, como `TheTopUpOutdatesALiquidatedQuincenaWithDaysOneAndTwo`.
- **I2 `ACompanyWithTopUpPaysNoComplementWhenTheAbsenceChoosesNone`** (C2): `SaveTopUpAsync`, alta 14-18 dic con `None` y
  motivo, liquidar → ninguna línea `absence_complement:` (complemento 0) y `summary.absencePay` 133.340.
- **I3 `AOneDayInitialsChoicePaysDayTwoInItsExtension`** (C4): compañía sin configuración, inicial 15-15 dic con
  `FirstTwoDays` y prórroga 16-18 dic sin campos. Liquidar la primera: complemento de la inicial **33.330**. Abrir y liquidar
  la segunda: línea `absence_complement:{prórroga}` de **33.330** y `AbsenceAmount` 200.010.
- **I4 `ChangingTheChoiceOutdatesOnlyTheLiquidatedQuincenaThatReadsDaysOneAndTwo`** (C7, y C3 en la huella): inicial 14-15 dic
  y prórroga 16-18 dic creadas por la API (sin campos) con las quincenas en borrador; liquidar la primera, abrir y liquidar
  la segunda (como `EditingAnOldLinkOutdatesTheQuincenasItsExtensionReaches`); antes del cambio, ninguna con
  `sourceChanged`. `PUT` de la inicial con las mismas
  fechas y `FirstTwoDays` + motivo → la primera queda `outdated` y `sourceChanged`; la segunda, ni `outdated` ni
  `sourceChanged`. Liquidar de nuevo la primera → `absence_complement:{inicial}` 66.660.
- **I5 `ChangingTheChoiceWithDayOneInAFrozenQuincenaIsNotEditable`** (C6, `[Theory]` `approve`/`close`): quincena aprobada
  (y cerrada en el segundo caso), `SaveRowAsync` 14-18 dic; `PUT` con las mismas fechas y `FirstTwoDays` + motivo → 422
  `payroll.period.not_editable` y la lista sigue en `CompanyPolicy`; un `PUT` que sólo cambia `notes` sigue en 200. Deja
  **`PayrollAbsences_put_top_up_frozen_quincena_422.json`** (caso `approve`).

Y en `PayrollLeaveAttachmentsApiTests`:

- **M1 `TheReasonNeverReachesMyRequestsTheAuditNorTheFailures`** (C9 y «aprobación de solicitudes crean con
  `CompanyPolicy`»): aprobar una incapacidad (como `ApprovingAnIllnessRegistersTheAbsence`) → su ausencia trae
  `topUp.choice` `CompanyPolicy`. El revisor hace `PUT` con `FirstTwoDays` y «Motivo reservado de prueba» (200) y otro con un
  motivo de 201 caracteres que empieza igual (422). `MineAsync` del empleado, `audit.entries` y
  `platform.request_failures` del tenant (`TenantTextsAsync`) no contienen `"Motivo reservado"`.

Cambio esperado: ninguno de producción. GREEN: I1 a I5 y M1 filtradas; al final del bloque, las clases
`PayrollAbsencesApiTests`, `PayrollAbsencesPeriodsApiTests`, `PayrollPersistenceTests` y `PayrollLeaveAttachmentsApiTests`
completas, una vez, en fila (nunca dos corridas de integración a la vez).

### Cobertura de los criterios

| Criterio | Pasos y pruebas |
|---|---|
| C1 Compañía `None` + `FirstTwoDays` completa | B2, P1, **I1** |
| C2 Compañía `FirstTwoDays` + `None` = 0 | B2, P1, **I2** |
| C3 Sin elección, liquidación y huella idénticas | D1, B2 (`CompanyPolicy`), B1/`InputFingerprintTests`/`AbsenceGoldenTests` sin editar, I4 (`sourceChanged` falso antes del cambio y en la segunda) |
| C4 Inicial de un día: el día 2 sigue a la inicial | B3, R2, P3, **I3** |
| C5 Explícita sin motivo → 422 `errors.topUpReason` | V2, **A4** |
| C6 Día 1 o 2 en aprobada o cerrada → `not_editable` | R1, L1, **I5** |
| C7 Deja desactualizada la liquidada que lee esos días | R3, L2, **I4** |
| C8 `PUT` sin campos conserva; prórroga u otro tipo borra | D2, **A3** |
| C9 Motivo fuera de auditoría y «Mis solicitudes» | V3, **A5**, **M1** |

### Evidencia

Contrato de `docs/evidencia.md` del plugin `qcode-dev-ai` 0.35.0: `{ prueba, peticion, respuesta }` en
`TestResults/evidencia/` bajo la raíz del worktree, con `tests/Shared/ApiEvidence.cs`, sólo datos de seed (motivos de prueba sin
diagnóstico).

| Archivo | Prueba que lo deja |
|---|---|
| `PayrollAbsences_put_top_up_choice.json` | A2 `ThePutSavesAnExplicitChoiceThatSurvivesTheCompanyPolicy` |
| `PayrollAbsences_put_top_up_without_reason_422.json` | A4 `AWrongChoiceOrReasonIs422OnItsField` |
| `PayrollAbsences_preview_top_up_choice.json` | P1 `ThePreviewFollowsTheChoice` |
| `PayrollLiquidation_top_up_choice_line.json` | I1 `ACompanyWithoutTopUpCompletesDaysOneAndTwoWhenTheAbsenceChoosesIt` |
| `PayrollAbsences_put_top_up_frozen_quincena_422.json` | I5 `ChangingTheChoiceWithDayOneInAFrozenQuincenaIsNotEditable` |

## 7. Atajos prohibidos

- Resolver la elección dentro del motor, en `EngineSettings` o con un campo nuevo en `AbsenceInput`: cambia huellas de quien
  no tiene excepción (C3).
- Calcular en `PreviewAbsence` con una fórmula propia en vez de `AbsencePayRule.TopUp`.
- Meter `TopUpChoice` en `AbsenceReach.SameData` para «reutilizar» la marca: desactualiza quincenas que no leen los días 1 y 2.
- Marcar `outdated` o validar el bloqueo dentro del handler en vez de `AbsenceLocks`, o saltarse `EnsureUnlockedAsync` en la
  rama de sólo texto.
- Copiar la elección a las prórrogas o leerla de la prórroga en vez de la inicial.
- Armar el 422 a mano en el handler (`ValidationException` construida ahí) en vez del validador.
- El motivo (o el valor de la elección) en la auditoría, en un log, en un mensaje de error o en una etiqueta; el tipo de
  ausencia en un mensaje nuevo.
- Editar casos que ya existen en `AbsenceInputBuilderTests`, `InputFingerprintTests`, `AbsenceGoldenTests`, `AbsenceReachTests`
  o `AbsenceLocksTests` para que pasen: si cambian, «sin elección, idéntica a hoy» dejó de cumplirse.
- Números esperados calculados con la misma fórmula del código: van literales, con la cuenta en el comentario (tabla de §1).
- Un `Up` que borre, pise o convierta datos, o un `UPDATE` que rellene filas viejas (el default ya las llena).
- Evidencia tomada a mano (un `curl` o una captura): sale de A2, A4, P1, I1 e I5.
- Datos reales en una captura o un `.json`: sólo datos de seed del harness.

## 8. Lo que queda al criterio del implementador

- El texto exacto de los mensajes de validación, siempre tuteando, sin repetir el motivo ni nombrar el tipo de ausencia.
- Si `ResolveTopUp` devuelve una tupla o un `record` pequeño, y si vive en `AbsenceWrites` o en un archivo propio del mismo
  namespace.
- Si renombra la variable `onlyNotes` de `UpdateAbsenceHandler` o sólo actualiza su comentario.
- Cómo calcula los días con ordinal 1 y 2 en `TopUpStarts` (helper privado compartido con `Readings` o no), mientras el
  resultado sea el de R1 a R3.
- Cómo arma cada escenario de integración con los helpers que ya tienen las clases (`NewSceneAsync`, `SaveRowAsync`,
  `LiquidatedAsync`, `ApprovedAsync`, `OpenSecondHalfAsync`, `SaveTopUpAsync`, `ReportedAsync`, `ApproveAsync`).
- El timestamp de la migración.

### Notas para quien cierra la rama

- La entrada **Excepción de complemento** va a `docs/glosario.md` en `develop`, junto con la fila de `docs/estado.md`.
- Tarjeta del frontend (<https://trello.com/c/5ytkNK8Z>): contrato final = el de §1, con `topUp` nulo en otro tipo o en
  prórroga, `companySetting`/`companyTopUp` por nombre, y los textos de §2.3 como guía de la pantalla.
- **Efecto en cadena, como en el spec previo:** al volver a liquidar una primera quincena que gana o pierde complemento, una
  segunda `Liquidated` del mismo mes queda con `sourceChanged` porque su IBC lee lo que pagó la primera. Cambiar la elección por
  sí solo no la marca (I4).
- Durante el rollout, un pod viejo que edita una ausencia no escribe las columnas nuevas: conserva la elección guardada aunque
  cambie el tipo. El builder sólo la usa en una `GeneralIllness` inicial, así que no paga de más; la siguiente edición con un
  pod nuevo la limpia.
