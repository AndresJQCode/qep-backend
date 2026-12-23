# 650 — Proyectos: armar el borrador de cobro por horas

- Tarjeta: 650, <https://trello.com/c/36HtGWpC>. Rebanada 9 de 21, primera de dos de backend; la segunda es la 651 (<https://trello.com/c/YqL2nmbG>).
- Rama: `feature/project-charge-drafts-650`, desde `develop` `b21c2878a` (ya trae 647, 648 y 713).

En las rutas de este documento, `P` es `src/Modules/Projects/Modules.Projects`, `B` es `src/Bootstrapper` y `T` es `tests/Modules/Projects/Modules.Projects`
(`P.Domain/X.cs` es `src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

Convertir las horas sin cobrar de un proyecto en un borrador de cobro que alguien revisa antes de confirmar.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa 16 (CobroMes)
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

Criterios de aceptación (copiados de la tarjeta; el número es sólo para citarlos):

- (CA-1) La base garantiza que una hora no entre en dos cobros y que haya un solo borrador abierto por proyecto, también con dos llamadas a la vez.
- (CA-2) Lo que no se puede valorar sale en `unpriceable` con su razón y no entra al total.
- (CA-3) Una línea con tarifa de la configuración lo dice en `rateSource`.
- (CA-4) Una hora de un período anterior sale con `late`.
- (CA-5) El IVA sale del tipo de servicio; si la empresa que factura no cobra IVA, ninguna línea lo lleva.
- (CA-6) Un corte cambiado rige desde el siguiente.

Fuera: editar líneas, confirmar y borrar el borrador (651), corte automático (rebanada 10) y anticipo (11). Lo que no cambia: los cobros por hitos.

## 2. Diseño

### 2.1 Términos

- **Cobro** (`ProjectCharge`): lo que se le cobra al cliente de un Proyecto en un momento dado, antes y después de facturarlo. Evitar: cuenta de cobro.
- **Corte** (`BillingCut`): día del mes en que las horas sin cobrar pasan a un Cobro en borrador.
- **Por lo ejecutado** (`Executed`): forma de cobro por las horas trabajadas. Evitar: por ejecutado.

Los tres ya están en `docs/glosario.md`. También se usan de ahí **Registro de tiempo** (`TimeEntry`), **Rol** (`ProjectRole`), **Empresa** (`Company`),
**Épica** (`ProjectEpic`) y **Proyecto en blanco**.

### 2.2 Lo verificado en el código

| Hecho | Consecuencia |
| --- | --- |
| `project_time_entries.charge_id` es una columna con FK `SET NULL` y `CK_project_time_entries_claim`. Ningún código la escribe con un cobro. | «Una hora no entra en dos cobros» ya lo da la forma de la tabla; falta reclamar subiendo `Version`. |
| `project_charges` no tiene índice sobre `status = 'Draft'`, y nada escribe hoy un `Draft`. | Falta el índice único parcial; crearlo no choca con datos. |
| `ProjectCharge.VoidNotAllowed` lanza `InvalidOperationException` para `Draft`. | En cuanto exista un borrador, `POST …/void` sobre él sería 500. Se arregla aquí. |
| `CompanyBankAccount` no tiene id, a propósito (es un value object y el `PUT` de la empresa reemplaza la lista). | `billingAccountId` no puede existir: ver desviación D-1. |
| `project_billing_settings` tiene `version` y equipo, nada de corte ni de empresa. | Gana columnas y conserva la misma `version`. |
| `ProjectsBillingPlan.CutDay` lo leen `GET …/billing` y `ProjectMemberRatesLoader` (horas sin cobrar). | Los dos tienen que ver el corte cambiado, por una sola regla. |
| Quotations calcula el IVA con `ChargesVat && ItemizesTax`; `ItemizesTax` es `TaxCountries.ItemizesTaxIn(currency, country)` (`BuildingBlocks.Domain`). | Projects usa la misma regla de país sin ver Quotations. |

### 2.3 Piezas

| Pieza | Capa y patrón | Qué hace |
| --- | --- | --- |
| `BillingCutSchedule` | Domain, función pura | El corte vigente de un proyecto: el día y desde cuándo rige. Envuelve `BillingCut`. |
| `ProjectBillingSettings` (crece) | Domain, raíz propia | Día de corte cambiado, empresa que factura y cuenta. Misma `Version` del equipo. |
| `ProjectCharge.StartDraft`, `IsOpenDraft` | Domain, fábrica del agregado | El Cobro `Executed` en `Draft` con su período. |
| `Project.ClaimTimeEntry` → `TimeEntry.Claim` | Domain | Reclama un registro y sube su `Version`. |
| `ProjectChargeDraft` y `ChargeDraftCalculator` | Domain, función pura | Líneas, no valorables, fases, IVA y montos de un borrador. |
| `ProjectChargeDraftReader` | Application | Lee lo que el cálculo necesita y lo llama. Único camino a los montos de un borrador. |
| `UpdateProjectBillingSettingsHandler`, `CreateProjectChargeDraftHandler`, `GetProjectChargeHandler` | Application, CQ propio | Un caso de uso por ruta. |
| `ProjectChargeWriter.CreateDraftAsync` | Application | Crea bajo el candado del consecutivo que ya existe. |
| `IProjectsCompanyLookup` / `ProjectsCompanyLookup` | Puerto en Application, adaptador en Bootstrapper | La Empresa: nombre, país, si cobra IVA, si está activa y sus cuentas. |
| `ProjectsBillingIssuer` | Campo nuevo de `ProjectsBillingPlan` | La empresa que factura congelada en la cotización. |
| Migración `AddProjectChargeDrafts` | Infrastructure | Columnas, CHECK e índice único parcial. |

### 2.4 El borrador se calcula al leer; no guarda montos ni líneas

Una hora de un borrador se puede editar, borrar o apartar, y su tarifa o su tipo de servicio pueden cambiar. Por eso el borrador guarda sólo **qué horas
reclama** (`charge_id`) y su período; `ProjectChargeDraftReader` calcula lo demás en cada lectura: `GET …/charges/{chargeId}`, la respuesta del `POST` y
`charges[]` de `GET …/billing`. En la base, `base`, `taxable_base`, `exempt_base` y `tax_amount` de un borrador valen `0`; los escribe la 651 al confirmar,
junto con las líneas congeladas. `OrdersReportSource` sólo lee `Invoiced` y `Paid`, así que ese `0` no llega a ningún informe.

El borrador reclama **todas** las horas facturables sin cobrar hasta `through`, también las que hoy no se pueden valorar: al corregir el rol, la tarifa o el
tipo de servicio, la hora pasa sola de `unpriceable` a `lines`. Una hora registrada después de crear el borrador no entra: queda sin cobrar para el siguiente.

### 2.5 Concurrencia (CA-1)

`ProjectChargeWriter.CreateDraftAsync` usa `CreateUnderNumberLockAsync`: transacción, consecutivo (deja bloqueada la fila del contador de la empresa), lectura
**ya con el candado**, decisión, alta, auditoría, guardado y commit. Ese método hoy lee un `ProjectCharge?`; se vuelve genérico en lo leído (`TSeen`) para que el borrador lea
el borrador abierto y las horas reclamables sin copiar el orden del candado. Los dos usos actuales no cambian de comportamiento.

- **Un solo borrador:** el segundo clic espera el candado, ve el borrador y responde 409 `projects.charge.draft_open`. La red es
  `IX_project_charges_open_draft`, único sobre `project_id` con filtro `status = 'Draft'` (cualquier `kind`: la rebanada 16 también crea borradores).
  `ProjectsUnitOfWork` lo traduce por nombre al mismo 409.
- **Una hora, un cobro:** `TimeEntry.Claim` escribe `charge_id` y sube `Version`. Un `PUT`, `DELETE` o `PUT …/billable` en vuelo y el reclamo no pueden ganar los dos: el que
  llega tarde recibe 412 `concurrency.conflict`, que el `POST` también puede dar.
- **Sin carrera con la confirmación:** la 651 tiene que subir la `Version` de cada registro al confirmar y al soltar (ver §2.10).

### 2.6 Corte (CA-6)

`BillingCutSchedule(int? CutDay, DateOnly? ChangedOn, DateOnly? CutBeforeChange)`:

- `Of(int? quotedCutDay, ProjectBillingSettings? settings)`: sin cambio guardado (`CutDayChangedOn` nulo) rige el de la cotización; con cambio, el guardado, y ahí
  `null` significa «último día del mes». `ChangedOn` es lo que distingue «nadie lo cambió» de «lo dejaron en el último día».
- `NextOn(today)`: `BillingCut.NextOn(today, CutDay)`.
- `LastBefore(date)`: el corte con el día vigente, si cayó en `ChangedOn` o después; si no, `CutBeforeChange`, siempre que sea anterior a `date`. Con una fecha anterior a ese corte
  viejo, cae al cálculo con el día vigente (no se guarda más historia que el último cambio).

Al cambiar el día se guarda el último corte que de verdad pasó (`LastBefore(today)` con el calendario anterior). Sin eso, pasar del 15 al 18 un día 20 inventaría un corte del 18 que nunca
hubo y marcaría como tardías horas que no lo son. `GET …/billing`, horas sin cobrar y el borrador usan esta clase; ninguno vuelve a llamar a `BillingCut` directo.

### 2.7 Empresa que factura e IVA (CA-5)

- **Proyecto en blanco:** empresa y cuenta de los ajustes. Si cobra IVA y su país se leen de la Empresa en cada lectura del borrador; la 651 los congela al confirmar.
- **Proyecto con cotización:** las de `Quotation.BillingAccount`, con el `ChargesVat` y el país que la cotización congeló. Es lo que el cliente aprobó y lo que usan sus hitos.
- La tasa efectiva de una línea es la del tipo de servicio (`IProjectsCatalogLookup`, por la variante del `ServiceType`) si `ChargesVat && TaxCountries.ItemizesTaxIn(currency, country)`; si no,
  `0`. Un producto sin tasa vale `0`, como en Quotations. Un tipo de servicio archivado sigue valiendo para una historia que ya lo tiene.
- El IVA se calcula por tipo de servicio sobre la suma de sus líneas: `Round(base × tasa / 100, 2, AwayFromZero)`. El total suma esos valores.
- `billing_company_id` no tiene FK: `ProjectsUnitOfWork` toma el candado compartido de `CompanyReferenceLock` en el mismo guardado que el de cliente, y `CompanyUsageChecker` lee la columna, o
  borrar la empresa la dejaría colgando.

### 2.8 Cálculo

- **Valor de una línea:** `HourValue.Of(minutes, hourlyRate)`, redondeado por registro, con la tarifa de `ProjectMemberRates` (`ProjectMemberRatesLoader`). `rateSource` es `Quoted` o `Settings` (CA-3).
- **`late` (CA-4):** la fecha es anterior a `periodFrom`. `periodTo` es `through` y `periodFrom` es el día siguiente a `schedule.LastBefore(through)`; los dos se guardan al crear.
- **`unpriceable` (CA-2):** una sola razón por hora, en este orden:
  1. `NoRole`: la persona no tiene rol en el equipo, o la configuración ya no conoce ese rol.
  2. `NoRate`: el rol no tiene tarifa en la moneda del proyecto (decisión del owner en la 713; se arregla en la configuración de roles).
  3. `NoServiceType`: la historia no tiene tipo de servicio, o la variante de ese tipo ya no está en el catálogo (no se sabe su IVA, y un `0` callado cobraría de menos).
- **`phases[]`:** una por Épica, en el orden del tablero, aunque esté en cero; las horas de historias sin épica van en una fila con `epicId` y `name` nulos, sólo si hay algo que mostrar. Montos antes de IVA:
  - `estimated`: `Σ horas × tarifa` de las estimaciones de `QuotedScope` de la fase de la que nació la épica (`SourcePhaseId`), con `ProjectRateCard`. `null` en una épica creada en el proyecto, en un
    proyecto en blanco o si algún rol estimado no tiene tarifa. Los ítems sueltos del alcance van a la fila sin épica.
  - `billed`: el valor de las horas de la fase ya reclamadas por un cobro `Confirmed`, `Invoiced` o `Paid`, con la tarifa de hoy.
  - `thisCharge`: la suma de las líneas de la fase.
  - `percent`: `(billed + thisCharge) / estimated × 100` a dos decimales; `null` sin estimado o con estimado `0`. `overEstimate`: `billed + thisCharge > estimated`.

### 2.9 Contrato

Base `/api/v1/tenants/{tenantId}`, permiso `projects.billing.manage` (ruta y handler). 403, 404 `projects.project.not_found`, 412 y 428 como en el resto del módulo.

**`PUT /projects/{id}/billing/settings`**, `If-Match` con la `version` de `GET …/billing` (`"0"` vale):

```
{ cutDay: 1..28 | null, billingCompanyId: guid | null, billingAccount: { bankName, accountNumber, currency } | null }
```

- `200` con `ProjectBillingDto`. Reemplaza los tres valores: `cutDay: null` es «último día del mes». Sin cambios no sube la versión ni audita.
- Orden: 403, 422 `validation.failed` (`cutDay`, campos de `billingAccount`), 404, 422 `projects.charge.mode_invalid` (proyecto `Fixed`), 412, y las reglas de empresa.
- **Proyecto con cotización:** una empresa o una cuenta distintas de las de la cotización son 422 `projects.billing.from_quotation` en el campo; nulas o iguales se aceptan y no se guardan.
- **Proyecto en blanco:** 422 `projects.billing.company_invalid` en `billingCompanyId` si la empresa no existe en este espacio de trabajo o se elige una inactiva; en `billingAccount` si la cuenta no es de esa
  empresa, no está en la moneda del proyecto o viene sin empresa. Una empresa sin cuenta vale. Una vez elegida se cambia, no se quita: 422 `projects.charge.company_required` en `billingCompanyId`.

**`POST /projects/{id}/charges/drafts`** `{ through }`: `201` con el detalle del cobro y `Location` a `GET …/charges/{chargeId}`.

- Orden: 403, 422 `validation.failed` en `through` (ausente o anterior a 2000-01-01), 404, 422 `projects.charge.mode_invalid` (`Fixed`), 422 `validation.failed` en `through` (posterior a hoy en la zona de la empresa), 422
  `projects.charge.company_required` (sin empresa que factura), y bajo el candado 409 `projects.charge.draft_open` con `extensions.chargeId` y 422 `projects.charge.nothing_to_bill` (ninguna hora
  facturable sin cobrar hasta esa fecha). 412 si una hora cambió en ese instante.
- Funciona con el proyecto pausado, como marcar un hito.

**`GET /projects/{id}/charges/{chargeId}`**: `200` con el detalle, 404 `projects.charge.not_found`.

```
{ charge: ProjectChargeDto, currency, billingCompany: { id, name, chargesVat } | null,
  lines: [{ timeEntryId, storyId, storyKey, storyTitle, epicId, phaseName, memberId, memberName, roleId, roleName, date, minutes,
            hourlyRate, rateSource, serviceTypeId, serviceTypeName, taxPercentage, value, included, late }],
  unpriceable: [{ timeEntryId, storyId, storyKey, storyTitle, memberId, memberName, date, minutes, reason }],
  phases: [{ epicId, name, estimated, billed, thisCharge, percent, overEstimate }],
  taxes: [{ taxPercentage, base, taxAmount }] }
```

- El desglose del total son los montos de `charge` (`base`, `taxableBase`, `exemptBase`, `taxAmount`, `total`) más `taxes[]`, una fila por tasa.
- `included` es siempre `true` hasta la 651. Orden de `lines` y `unpriceable`: fecha, `storyKey` por número, persona e id.
- Un cobro de hito o de soporte responde sus montos congelados con las cuatro listas vacías.

**`GET /projects/{id}/billing`** (ya existe, suma): `billingCompany`, `billingAccount`, `cutDay` y `nextCutOn` con el corte cambiado, los montos calculados y `periodFrom`/`periodTo` del borrador en `charges[]`, y en
`allowedActions` `EditBillingSettings` (`Executed`), `ChooseBillingCompany` (en blanco) y `CreateChargeDraft` (`Executed` sin borrador abierto). Los totales no cambian: un borrador no es cobrado.

**`POST …/charges/{chargeId}/void`** sobre un borrador: 422 `projects.charge.not_confirmed` (código que ya existe) en vez de un 500.

#### Desviaciones del contrato aprobado

- **D-1.** `billingAccountId` pasa a `billingAccount {bankName, accountNumber, currency}`: la cuenta de una empresa no tiene id. Es la forma de `QuotationBillingAccountRequest`.
- **D-2.** Tercera razón de `unpriceable`: `NoRate`.
- **D-3.** «historia, fase, persona, rol, fecha» viajan con los nombres en inglés del módulo, con sus ids. `unpriceable[]` lleva además historia, persona, fecha y minutos: la pantalla dice a dónde ir a corregir.
- **D-4.** `phases[]` suma `epicId`; los montos son antes de IVA (regla común de la necesidad) y `estimated` y `percent` admiten `null`.
- **D-5.** El 409 `draft_open` lleva `extensions.chargeId`, para que la pantalla abra ese borrador (la 652 lo pide).
- **D-6.** `PUT …/billing/settings` también responde `projects.charge.mode_invalid`, `projects.charge.company_required` y `validation.failed`, y devuelve el plan de cobro.
- **D-7.** `GET …/billing` suma `billingCompany`, `billingAccount` y tres acciones: sin ellas el formulario no puede mostrar lo guardado.
- **D-8.** El detalle anida el cobro en `charge`, para reutilizar `ProjectChargeDto` tal cual.

### 2.10 Lo que la 651 recibe

- Confirmar congela líneas, montos, empresa e IVA; suelta lo desmarcado y lo que siga en `unpriceable`; sube la `Version` de **cada** registro que quede o salga; y cambia `billed` a las líneas congeladas.
- Borrar el borrador y anular el cobro dejan `charge_id` en `null` y también suben la `Version`.
- Editar una hora de un borrador no sube la `Version` del cobro: la 651 decide cómo avisa si el contenido cambió desde que se leyó.
- Entre la 650 y la 651 un borrador no se puede confirmar ni borrar: conviene desplegarlas juntas.

### 2.11 Decisiones tomadas

- Decisión tomada: el borrador no guarda montos ni líneas, se calcula al leer; alternativa: guardarlos y recalcular en cada cambio de hora; se deshace con: revertir el commit de `ProjectChargeDraftReader`.
- Decisión tomada: las horas no valorables también quedan reclamadas por el borrador; alternativa: dejarlas sin cobrar; se deshace con: filtrar antes de `ClaimTimeEntry`.
- Decisión tomada: si todas las horas son no valorables, el borrador se crea en 0 y dice las razones; alternativa: 422 `nothing_to_bill`; se deshace con: una condición en `CreateDraftAsync`.
- Decisión tomada: en un proyecto con cotización manda el «cobra IVA» que la cotización congeló, no el de la Empresa hoy; alternativa: el de hoy; se deshace con: leer `IProjectsCompanyLookup` también ahí.
- Decisión tomada: `phases[]` va en dinero y no en minutos; alternativa: minutos, como `estimatedMinutes` de la rebanada 18; se deshace con: cambiar la suma en `ChargeDraftCalculator`.
- Decisión tomada: `billed` usa la tarifa de hoy hasta que la 651 congele líneas; alternativa: responder 0; se deshace con: cambiar la consulta de `billed`.
- Decisión tomada: `through` no puede ser posterior a hoy; alternativa: aceptarla; se deshace con: quitar esa comprobación.
- Decisión tomada: la empresa de un proyecto en blanco se cambia pero no se quita; alternativa: permitir `null` y tolerar un borrador sin empresa; se deshace con: quitar esa regla.

### 2.12 Alternativas descartadas

- **Guardar los montos al crear y dejarlos así (el camino corto):** una hora editada dejaría el borrador mintiendo.
- **Recalcular el cobro desde `PUT`, `DELETE` y `billable` de una hora:** acopla registrar tiempo con cobrar, y no cubre un cambio de tarifa, rol o tipo de servicio.
- **Tabla de líneas en esta tarjeta:** sólo la necesita lo confirmado; crearla aquí deja una tabla sin quien la escriba.
- **Comprobar el borrador abierto sólo en el handler (corto):** dos llamadas a la vez pasan las dos.
- **`SELECT … FOR UPDATE` de las horas:** `Version` ya separa las tres rutas que las cambian; sería un segundo mecanismo.
- **Darle id a `CompanyBankAccount`:** contradice una decisión escrita de Companies, y el `PUT` de la empresa reemplaza las filas, así que el id no sería estable.
- **Pisar sólo `cutDay` sin guardar el corte anterior (corto):** rompe CA-6 hacia atrás.
- **Leer `companies.companies` por SQL desde Projects:** salta el puerto y rompe `ProjectsLayerTests` en espíritu.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| --- | --- |
| `BillingCutSchedule` | `P.Domain/BillingCut.cs` |
| Cambio en `ProjectBillingSettings` | `ReplaceTeam` en el mismo archivo (devuelve si cambió, sube `Version` una vez) |
| `ProjectCharge.StartDraft` | `Mark` y `BornVoided` en `P.Domain/ProjectCharge.cs` |
| `Project.ClaimTimeEntry` / `TimeEntry.Claim` | `Project.SetTimeEntryBillable` / `TimeEntry.SetBillable` |
| `ChargeDraftCalculator` | `UnbilledTimeComposer` en `P.Application/ProjectUnbilledTime.cs` (función pura que no consulta) |
| `ProjectChargeDraftReader` | `ProjectMemberRatesLoader` en `P.Application/ProjectTimeBilling.cs` |
| `PUT …/billing/settings` | `ReplaceProjectTeamHandler` en `P.Application/ProjectTeam.cs` y su endpoint (`IfMatchZero.Accepted`) |
| Alta del borrador | `ProjectChargeWriter.MarkAsync` en `P.Application/ProjectCharges.cs` |
| 409 con `chargeId` | `P.Application/ProjectQuotationHasProjectException.cs` |
| Fecha futura con «hoy» de la empresa | `ProjectCharge.SetPayment` |
| `ProjectsCompanyLookup` | `B/PosCompanyLookup.cs` |
| Comparar la cuenta con las de la empresa | `QuotationBillingAccountVerifier` (`src/Modules/Quotations/Modules.Quotations.Application`) |
| Dos candados en un guardado | `SaveHoldingReferencesAsync` en `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationsUnitOfWork.cs` |
| Índice único parcial y su traducción | `LiveChargeSupportIndex` en `ProjectsDbContext.cs` y `ProjectsUnitOfWork.cs` |
| Migración | `P.Infrastructure/Persistence/Migrations/20261223012307_AddTimeEntryBilling.cs` |
| Prueba de dos llamadas a la vez | `TwoClicksAtOnceLeaveOneCharge` en `T.IntegrationTests/ProjectChargesApiTests.cs` |
| Prueba de la carrera con el borrado de la empresa | `tests/Modules/Payroll/Modules.Payroll.IntegrationTests/CompanyReferenceLockApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el `Up` no borra ni pisa datos; TDD con evidencia; 403 y nunca 404 entre empresas; BFF con el motivo en el DTO; errores de base traducidos por nombre de índice en Infrastructure; validador para texto libre;
  auditoría en la misma transacción; editar los `.cs` con la herramienta de edición.
- `.claude/rules/projects.md`: el dinero sale por `IProjectsBillingPlanSource` y no llega al tablero; el candado del consecutivo va **antes** de leer; quien cobra sube la `Version` de los registros; la regla del estado vive en
  varios sitios; `Can…` decide las acciones (con su `Ignore` en `ProjectsDbContext`); el plan no lleva valores por defecto; `GET …/billing` y horas sin cobrar usan el mismo corte; consultas constantes.
- `.claude/rules/companies.md`: una tabla que nombra una empresa sin FK entra en `CompanyUsageChecker` **y** en la unidad de trabajo.
- `.claude/rules/sql-entre-modulos.md`: la columna que lee `CompanyUsageChecker` se documenta y se amarra con prueba.
- `.claude/rules/build-y-despliegue.md` y `.claude/rules/pruebas-y-entorno-local.md`: migración aditiva y pruebas filtradas.
- `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs`: Projects sólo referencia Tenancy. No se modifica.

## 5. Archivos

**Domain (`P.Domain`)**

- `BillingCutSchedule.cs` (nuevo): el corte vigente y el último que pasó.
- `ProjectChargeDraft.cs` (nuevo): resultado y entradas del cálculo, `UnpriceableReason` y `ChargeDraftCalculator`.
- `ProjectBillingSettings.cs`: corte, empresa y cuenta, y `ChangeBilling`.
- `ProjectCharge.cs`: `PeriodFrom`, `PeriodTo`, `StartDraft`, `IsOpenDraft` y el 422 de anular un borrador.
- `Project.cs` y `TimeEntry.cs`: reclamar un registro.
- `TimeEntryBilling.cs`: `ProjectMemberRates.RoleOf` (rol, nombre, tarifa y origen de una persona).
- `ProjectsErrorCodes.cs`: `projects.billing.company_invalid`, `projects.billing.from_quotation`, `projects.charge.draft_open`, `projects.charge.nothing_to_bill`, `projects.charge.company_required`, `projects.charge.mode_invalid`.

**Application (`P.Application`)**

- `ProjectBillingSettingsUpdate.cs` (nuevo): comando, cuerpo, validador y handler del `PUT`.
- `ProjectChargeDrafts.cs` (nuevo): crear el borrador, leer un cobro y `ProjectChargeDraftReader`.
- `ProjectChargeDraftOpenException.cs` (nuevo): el 409 con `chargeId`.
- `ProjectBilling.cs`: extrae `ProjectBillingComposer` para `GET` y `PUT`; corte vigente, empresa y acciones.
- `ProjectBillingDtos.cs`: campos nuevos y los DTO del detalle, con su motivo.
- `ProjectChargeComposer.cs`: recibe el `Project`; período y montos calculados de un borrador.
- `ProjectCharges.cs`: `CreateUnderNumberLockAsync<TSeen>` y `CreateDraftAsync`.
- `ProjectTimeBilling.cs` y `ProjectUnbilledTime.cs`: `LoadedProjectRates` lleva `BillingCutSchedule` en vez de `CutDay`.
- `ProjectBillingPlanReader.cs`: el plan en blanco con `Issuer` nulo.
- `ProjectsPorts.cs`: `ProjectsBillingIssuer`, `IProjectsCompanyLookup`, consultas nuevas de registros y ajustes en lote.
- `ProjectsAuditActions.cs`: `projects.billing_settings.updated`.

**Infrastructure (`P.Infrastructure`)**

- `Persistence/ProjectsDbContext.cs`: columnas, CHECK, índice `IX_project_charges_open_draft` e `Ignore` de `IsOpenDraft`.
- `Persistence/Migrations/<fecha>_AddProjectChargeDrafts.cs` (nuevo, con Designer y snapshot).
- `Persistence/ProjectsUnitOfWork.cs`: 409 por el índice y el candado de la empresa junto al de cliente.
- `Persistence/ProjectsRepositories.cs`: registros reclamables, reclamados y ya cobrados.
- `Persistence/ProjectChargeRepository.cs`: `FindOpenDraftAsync`.
- `Persistence/ProjectBillingSettingsRepository.cs`: `ListAsync` en lote (reemplaza `ListTeamsAsync`).

**Api y Bootstrapper**

- `P.Api/ProjectsEndpoints.cs`: las tres rutas.
- `B/ProjectsCompanyLookup.cs` (nuevo): adaptador de Companies.
- `B/ProjectsBillingPlanSource.cs`: `Issuer` desde `Quotation.BillingAccount`.
- `B/CompanyUsageChecker.cs`: `projects.project_billing_settings.billing_company_id`.
- `B/Registration/ProjectsRegistration.cs`: handlers, validadores, lector y puerto.

**Pruebas**

- `T.UnitTests`: `BillingCutScheduleTests.cs`, `ChargeDraftCalculatorTests.cs`, `UpdateProjectBillingSettingsHandlerTests.cs`, `UpdateProjectBillingSettingsValidatorTests.cs` y `ProjectChargeDraftHandlerTests.cs` (nuevos);
  `ProjectBillingSettingsTests.cs`, `ProjectChargeTests.cs`, `TimeEntryBillingTests.cs`, `ProjectBillingHandlerTests.cs`, `ProjectUnbilledTimeHandlerTests.cs`, `ProjectsRoutesTests.cs` y `ProjectsTestDoubles.cs` (crecen); los demás que arman
  `ProjectsBillingPlan` o `ProjectChargeComposer` sólo se ajustan para compilar.
- `T.IntegrationTests`: `ProjectChargeDraftsApiTests.cs`, `ProjectChargeDraftPersistenceTests.cs`, `ProjectBillingSettingsApiTests.cs` y `CompanyReferenceLockApiTests.cs` (nuevos); `ProjectsQuotationSeed.cs` (la aprobación siembra la empresa que factura) y `ProjectsApiHarness.cs`.
- `tests/Bootstrapper/Bootstrapper.UnitTests/CompanyUsageCheckerTests.cs`: la réplica y la fila nueva.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: sólo las claves de los dos validadores nuevos.

**Docs:** `README.md` (sección de cobros de Proyectos), `.claude/rules/projects.md`, `.claude/rules/companies.md`, `.claude/rules/sql-entre-modulos.md`. `docs/estado.md` no se toca en la rama.

## 6. Pasos

Cada paso es un commit y empieza por la prueba en rojo. Si el rojo es de compilación, basta la salida del build.

### Bloque 1 — Ajustes de cobro y corte

**Paso 1. El corte vigente (CA-6).** Prueba: `BillingCutScheduleTests`.

- `AChangedCutRulesFromTheNextOne`: día 15; el 2026-12-20 pasa a 18 → `LastBefore(2026-12-22)` = `2026-12-15`, `NextOn(2026-12-22)` = `2027-01-18`, `LastBefore(2027-01-19)` = `2027-01-18`.
- `TwoChangesInARowKeepTheLastRealCut`: 15 → 20 el 16 de diciembre, 20 → 28 el 17 → `LastBefore(2026-12-18)` = `2026-12-15`.
- `WithoutAChangeTheQuotedDayRules` y `AChangeToTheLastDayIsNotTheAbsenceOfAChange` (cotización 15, ajuste `null` con `ChangedOn` → `NextOn(2026-12-20)` = `2026-12-31`).

```csharp
public sealed record BillingCutSchedule(int? CutDay, DateOnly? ChangedOn, DateOnly? CutBeforeChange)
{
    public static BillingCutSchedule Of(int? quotedCutDay, ProjectBillingSettings? settings);
    public DateOnly NextOn(DateOnly today);
    public DateOnly LastBefore(DateOnly date);
}
```

**Paso 2. Los ajustes guardan corte, empresa y cuenta.** Prueba: `ProjectBillingSettingsTests`: `ChangingTheCutDayKeepsTheCutThatAlreadyHappened`, `ChangingOnlyTheCompanyDoesNotTouchTheCut`,
`TheSameValuesDoNotRaiseTheVersion`, `ChangingBillingAndTheTeamShareTheVersion`.

```csharp
public sealed record ProjectBillingAccount(string BankName, string AccountNumber, string Currency);
public sealed record ProjectBillingChange(int? CutDay, Guid? CompanyId, ProjectBillingAccount? Account);
public bool ChangeBilling(ProjectBillingChange change, int? quotedCutDay, DateOnly today, DateTimeOffset now);
```

**Paso 3. El dominio del borrador (CA-1).** Pruebas:

- `ProjectChargeTests.ADraftIsBornExecutedWithItsPeriodAndWithoutAmounts` y `VoidingADraftIsNotConfirmed` (422 `projects.charge.not_confirmed`).
- `TimeEntryBillingTests.ClaimingAnUnbilledEntryRaisesItsVersion` (también con el cobro anterior `Voided`) y `AClaimedBilledOrNonBillableEntryCannotBeClaimed`.

```csharp
public static ProjectCharge StartDraft(Guid tenantId, Guid projectId, long number, string concept, string currency,
    DateOnly periodFrom, DateOnly periodTo, Guid? createdByMemberId, DateTimeOffset now);   // Kind Executed, Status Draft
public void ClaimTimeEntry(TimeEntry entry, Guid chargeId, ProjectChargeStatus? currentClaim, DateTimeOffset now);  // Project
```

**Paso 4. Migración y persistencia (CA-1).** Prueba: `ProjectChargeDraftPersistenceTests` contra Postgres: `ASecondOpenDraftOfTheProjectIs409` (dos inserciones directas, sin el handler), `AVoidedOrConfirmedChargeDoesNotBlockADraft`,
`TheSettingsAndThePeriodSurviveTheRoundTrip`, `TheMigrationKeepsExistingSettingsAndCharges` y `AnEditInFlightLosesAgainstTheClaim` (dos scopes sobre el mismo registro: el segundo guardado da `RequestConcurrencyException`). El `Up`
sólo agrega:

- `project_billing_settings`: `cut_day integer`, `cut_day_changed_on date`, `cut_before_change date`, `billing_company_id uuid`, `billing_bank_name varchar(120)`, `billing_account_number varchar(32)`, `billing_account_currency varchar(3)`,
  todas nulas; CHECK `CK_project_billing_settings_cut_day`: `cut_day IS NULL OR cut_day BETWEEN 1 AND 28`.
- `project_charges`: `period_from date` y `period_to date`, nulas; índice único `IX_project_charges_open_draft`.

**Paso 5. Borrar una empresa no deja ajustes colgando.** Pruebas: `CompanyUsageCheckerTests` con `("projects.project_billing_settings", "billing_company_id")` y `CompanyReferenceLockApiTests` de Projects (guardar la empresa mientras se borra:
422 `projects.billing.company_invalid` y nada guardado). El cambio: fila en `CompanyUsageChecker` y grupo de `CompanyReferenceLock` en `ProjectsUnitOfWork`.

**Paso 6. La empresa que factura en el plan.** Prueba: integración `TheIssuerOfAQuotedProjectIsTheOneFrozenInTheQuotation` (cambiar después «cobra IVA» en la Empresa no lo mueve). El cambio: `ProjectsBillingPlan.Issuer` sin valor por
defecto, el adaptador y la siembra.

```csharp
public sealed record ProjectsBillingIssuer(Guid CompanyId, string? BankName, string? AccountNumber, string AccountCurrency, string? Country, bool ChargesVat);
```

**Paso 7. `PUT …/billing/settings` y `GET …/billing` (CA-6).** Pruebas:

- `UpdateProjectBillingSettingsValidatorTests`: `cutDay` 0 y 29; banco sin número.
- `UpdateProjectBillingSettingsHandlerTests`: orden de errores, `from_quotation` con otra empresa y aceptado con la misma, `company_invalid` por cada causa de §2.9, no se puede quitar la empresa, `mode_invalid` en `Fixed`, auditoría sólo con
  nombres de campos, sin cambios no audita.
- `ProjectUnbilledTimeHandlerTests.AChangedCutMovesOverdueOnlyFromTheNextCut`.
- Integración `ProjectBillingSettingsApiTests`: ida y vuelta con `If-Match` `"0"`, 412, 428, 403 sin permiso y desde otra empresa, y `BothScreensGiveTheSameCutAfterTheChange`.

### Bloque 2 — El borrador

**Paso 8. El cálculo (CA-2, CA-3, CA-4, CA-5).** Prueba: `ChargeDraftCalculatorTests`, con cifras hechas a mano:

- `EachEntryIsRoundedAndTheTaxGoesByServiceType`: tarifa 95.000 y 19 %; 90 min = 142.500,00 y 20 min = 31.666,67 → base 174.166,67, IVA 33.091,67, total 207.258,34.
- `AnExemptServiceTypeGoesToTheExemptBase`; `ACompanyThatDoesNotChargeVatPutsNoTaxOnAnyLine` (`taxPercentage` 0 en todas).
- `EveryUnpriceableEntrySaysOneReasonAndStaysOutOfTheTotal`: `NoRole`, `NoRate`, `NoServiceType`, y sin rol ni tipo sale `NoRole`.
- `ALineSaysWhereItsRateComesFrom`; `AnEntryBeforeThePeriodIsLate` (el primer día del período no lo es).
- `APhaseOverItsEstimateSaysSo`: estimado 950.000 y este cobro 174.166,67 → 18,33 %; con 900.000 ya cobrados → `overEstimate`. Sin estimado, `percent` `null` y `overEstimate` `false`.

```csharp
public enum UnpriceableReason { NoRole, NoRate, NoServiceType }
public sealed record ClaimedHour(Guid EntryId, Guid StoryId, int StoryNumber, string StoryTitle, Guid? EpicId, Guid MemberId, DateOnly Date, int Minutes, Guid? ServiceTypeId);
public sealed record ChargeServiceType(Guid Id, string Name, int TaxPercentage);
public sealed record ChargePhaseInput(Guid? EpicId, string? Name, decimal? Estimated, decimal Billed);
public static ProjectChargeDraft Compute(IReadOnlyList<ClaimedHour> hours, ProjectMemberRates rates,
    IReadOnlyDictionary<Guid, ChargeServiceType> serviceTypes, bool itemizesVat, DateOnly periodFrom, IReadOnlyList<ChargePhaseInput> phases);
```

**Paso 9. Las consultas de horas.** Prueba: `ProjectChargeDraftPersistenceTests.OnlyUnbilledEntriesUpToTheDateCanBeClaimed`, que recorre los cinco estados de `ProjectChargeStatus`, lo no facturable, la fecha límite inclusiva, otro proyecto y otra
empresa, y compara con `TimeEntryBilling.StateOf`. Es el cuarto sitio de esa regla: el comentario de `TimeEntryBilling` y `projects.md` lo nombran.

```csharp
Task<IReadOnlyList<TimeEntry>> ListClaimableAsync(Guid tenantId, Guid projectId, DateOnly through, CancellationToken ct);      // con seguimiento
Task<IReadOnlyList<TimeEntry>> ListByChargeAsync(Guid tenantId, Guid chargeId, CancellationToken ct);                          // sin seguimiento
Task<IReadOnlyList<BilledTimeGroup>> ListBilledGroupsAsync(Guid tenantId, Guid projectId, CancellationToken ct);               // historia, persona, minutos, conteo
Task<ProjectCharge?> FindOpenDraftAsync(Guid tenantId, Guid projectId, CancellationToken ct);                                  // IProjectChargeRepository
```

**Paso 10. Crear el borrador (CA-1, CA-2).** Pruebas:

- `ProjectChargeDraftHandlerTests`: cada error de §2.9 en su orden; `OnlyUnpriceableHoursStillMakeADraft`; el período con día de corte 15 y `through` 2026-12-22 es del 16 al 22; una sola auditoría `projects.charge.created`.
- Integración `ProjectChargeDraftsApiTests.TwoDraftsAtOnceLeaveOne`: un 201 y un 409 `draft_open` con el `chargeId` del ganador, un cobro y sus horas en `InDraft`.
- `ADraftCanBeCreatedOnAPausedProject`, 403 sin permiso y desde otra empresa.

**Paso 11. Leer el cobro (CA-2 a CA-5).** Pruebas en `ProjectChargeDraftsApiTests`:

- `TheDraftShowsItsLinesPhasesAndTotals`: proyecto cotizado en COP con un rol cotizado y otro de la configuración, dos tipos de servicio y una hora tardía.
- `TheDraftFollowsItsHours`: editar los minutos, apartar una hora, borrar otra y darle rol a una persona cambian la respuesta sin tocar el cobro.
- `TheDraftOfABlankProjectWhoseCompanyDoesNotChargeVatHasNoTax`; `ADraftInTheBillingPlanCarriesItsCurrentTotal`; `AMilestoneChargeComesWithoutLines`; `VoidingADraftIs422`.

### Bloque 3 — Documentación

**Paso 12.** `README.md` y las tres reglas: contrato, borrador calculado al leer, `BillingCutSchedule` como único camino al corte, cuarto sitio del estado y lo que hereda la 651 (§2.10). Sin prueba propia; se comprueba con `ValidationErrorKeyTests`,
`ProjectsRoutesTests`, `ProjectsLayerTests` y `.\scripts\test-feature.ps1 -DryRun`.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 3, 4, 10 |
| CA-2 | 8, 10, 11 |
| CA-3 | 8, 11 |
| CA-4 | 8, 10, 11 |
| CA-5 | 6, 8, 11 |
| CA-6 | 1, 2, 7 |

## 7. Atajos prohibidos

- Leer el borrador abierto o las horas antes de tomar el consecutivo, o quedarse sólo con el índice o sólo con la lectura.
- Reclamar horas con un `UPDATE` por SQL o `ExecuteUpdate` sin subir `Version`.
- Guardar montos en el borrador «para la lista», o calcularlos en un segundo sitio.
- Comparar o convertir monedas fuera de `ProjectRateCard`, o redondear el total en vez de cada registro.
- Mandar una hora no valorable como línea en 0, o un IVA desconocido como 0.
- Dar un valor por defecto a `Issuer`, o esconder el corte nuevo en un parámetro opcional.
- Traducir el índice por `SqlState` sin mirar su nombre, o capturarlo en Application.
- Referenciar Companies, Catalog o Quotations desde Projects, o relajar `ProjectsLayerTests`.
- Probar la carrera con dobles: va contra Postgres.

Ningún atajo está aprobado en la tarjeta.

## 8. Lo que queda al criterio del implementador

- Cómo reparte los tipos nuevos en archivos, si un archivo pasa de un tamaño cómodo.
- El texto exacto de los mensajes (español, tuteando) y del `concept` del cobro; se propone «Horas trabajadas».
- La forma interna de `TSeen` y el orden de las consultas de `ProjectChargeDraftReader`, mientras no haya una por fila.
- Los ayudantes de siembra de las pruebas.

Risk: medio. Es dinero y toca `CreateUnderNumberLockAsync`, que usan los cobros por hito: sus pruebas tienen que seguir en verde sin cambiar lo que afirman. Durante el despliegue, un pod viejo muestra el corte de la cotización y un borrador en 0.
