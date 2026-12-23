# 651 — Proyectos: editar y confirmar el borrador de cobro por horas

- Tarjeta: 651, <https://trello.com/c/YqL2nmbG>. Rebanada 9 de 21, segunda de dos de backend; la primera es la 650 (<https://trello.com/c/36HtGWpC>).
- Rama: `feature/project-charge-confirm-651`, desde `develop` `07bdc9aaf` (ya trae la 650).

En las rutas de este documento, `P` es `src/Modules/Projects/Modules.Projects`, `B` es `src/Bootstrapper` y `T` es `tests/Modules/Projects/Modules.Projects`
(`P.Domain/X.cs` es `src/Modules/Projects/Modules.Projects.Domain/X.cs`). «Spec 650» es `docs/superpowers/specs/2026-12-23-project-charge-drafts-650-design.md`.

## 1. Qué y por qué

Quitar del borrador lo que no va en este cobro y confirmarlo, para que siga el mismo camino que un hito: factura y pago.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa 16 (CobroMes)
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

Criterios de aceptación (copiados de la tarjeta; el número es sólo para citarlos):

- (CA-1) Lo desmarcado sale en el siguiente borrador.
- (CA-2) Confirmado, cambiar una tarifa o un rol no mueve el cobro.
- (CA-3) Anular el cobro, o borrar el borrador, libera sus horas.
- (CA-4) Pasar el estimado de una fase avisa y deja confirmar.
- (CA-5) Un borrador sin líneas incluidas no se confirma.
- (CA-6) Un cobro confirmado se factura y se paga como uno de hito.

Fuera: corte automático (rebanada 10), anticipo (11) y la pantalla (<https://trello.com/c/foYsnd1a>). Lo que no cambia: los cobros de hito y de soporte.

## 2. Diseño

### 2.1 Términos

- **Cobro** (`ProjectCharge`): lo que se le cobra al cliente de un Proyecto en un momento dado, antes y después de facturarlo. Evitar: cuenta de cobro.
- **Registro de tiempo** (`TimeEntry`), **Por lo ejecutado** (`Executed`), **Rol** (`ProjectRole`), **Empresa** (`Company`) y **Épica** (`ProjectEpic`), como en `docs/glosario.md`.

No hay términos nuevos. «Desmarcar» es una acción de la pantalla; en el código es `excluded`, el nombre del contrato.

### 2.2 Lo verificado en el código

| Hecho | Consecuencia |
| --- | --- |
| El borrador guarda 0 en sus montos; `ProjectChargeDraftReader` los calcula leyendo él mismo las horas, sin seguimiento. | Confirmar tiene que congelar lo calculado con **las mismas filas** cuya `Version` sube: el lector recibe las horas ya leídas. |
| `ChargeDraftLine` no sabe de líneas excluidas y `ProjectChargeLineDto.Included` es `true` fijo. | El cálculo recibe lo excluido. |
| Nada suelta ni sostiene un registro reclamado: `TimeEntry` sólo tiene `Claim` y `SetBillable`. | Faltan dos métodos, los dos suben la `Version`. |
| `ProjectCharge.Void` no toca las horas. `StateOf` cuenta `Voided` como `Unbilled`, así que ya se podrían volver a cobrar. | CA-3 pide soltarlas de verdad (`charge_id` en `null`), y con `Version`. |
| `ListBilledGroupsAsync` da minutos y el lector los valora con la tarifa de hoy. | `billed` pasa a sumar líneas congeladas. |
| `billing_company_id` de los ajustes entra en `CompanyUsageChecker` y en `ProjectsUnitOfWork`. | Congelar la empresa en el cobro crea otra referencia sin llave foránea: entra en los dos sitios. |
| Factura, pago, totales de `GET …/billing` y `OrdersReportSource` miran el estado, no el tipo de cobro. | CA-6 no pide código nuevo, sólo que los montos queden escritos; se prueba de punta a punta. |
| `ProjectsUserReferenceProbe` exige que toda columna con un id de membresía entre ahí. | La persona de la línea congelada entra. |

### 2.3 Piezas

| Pieza | Capa y patrón | Qué hace |
| --- | --- | --- |
| `ProjectCharge.ExcludeEntries`, `Confirm`, `EnsureDraft` y `CanEditLines`, `CanConfirm`, `CanDelete` | Domain, reglas del agregado | Lo que permite un borrador; las `Can…` son la única regla (tarjeta 687). |
| `ProjectChargeLine` | Domain, entidad fuera del agregado, como `TimeEntry` | Una hora cobrada, congelada. Nace en `Confirm` y no cambia. |
| `Project.HoldTimeEntry` / `ReleaseTimeEntry` → `TimeEntry.Hold` / `Release` | Domain | Sostener o soltar un registro del cobro; las dos suben su `Version`. |
| `ChargeDraftCalculator` (crece) | Domain, función pura | Recibe lo excluido; expone `TaxesOf` para que lo congelado use la misma suma. |
| `SetProjectChargeLinesHandler`, `ConfirmProjectChargeHandler`, `DeleteProjectChargeDraftHandler` | Application, CQ propio | Un caso de uso por ruta. |
| `ProjectChargeWriter` (crece) | Application | Las tres escrituras y soltar horas al anular, con el mismo orden 404 → 412 → agregado. |
| `ProjectChargeDetailComposer` (crece) | Application | Arma el detalle de un borrador o de lo congelado por el mismo camino. |
| Migración `AddProjectChargeConfirmation` | Infrastructure | Columnas y tabla nuevas; no borra ni pisa nada. |

### 2.4 Lo desmarcado vive en el cobro

`project_charges.excluded_entry_ids uuid[]` guarda la lista completa que mandó la pantalla. Desmarcar es una decisión del borrador, no de la hora: escribe una sola fila, sube la `Version` del cobro y
no choca con quien edita sus horas. La hora desmarcada **sigue reclamada** (`InDraft`) mientras el borrador está abierto; se ve en `lines[]` con `included: false` y no suma a `charge`, `taxes[]` ni
`phases[].thisCharge`. Un id que ya no está en el borrador (la hora se borró o se apartó después) no tiene efecto. Al confirmar, la lista queda vacía: lo que salió se soltó.

### 2.5 Confirmar (CA-1, CA-2, CA-4, CA-5)

`ProjectChargeWriter.ConfirmAsync`, en un solo guardado:

1. Cobro con seguimiento: 404, versión distinta 412, no es borrador 422 `projects.charge.not_draft`.
2. Horas del cobro **con seguimiento** (`ListByChargeForUpdateAsync`) y `ProjectChargeDraftReader.ReadAsync` con esas mismas instancias.
3. `ProjectCharge.Confirm`: sin líneas incluidas es 422 `projects.charge.empty`. Si no, escribe montos, empresa y fases, pasa a `Confirmed`, sube la `Version` y devuelve las líneas congeladas.
4. Las horas incluidas se sostienen (`HoldTimeEntry`); las desmarcadas y las no valorables se sueltan (`ReleaseTimeEntry`). **Todas suben su `Version`.**
5. Auditoría y `SaveChanges`.

Pasar el estimado de una fase no frena nada: el aviso es `phases[].overEstimate`, que ya viaja en el borrador y queda congelado. Funciona con el proyecto pausado, como marcar un hito.

**Qué se congela.** En `project_charge_lines`, por hora incluida: ids de hora, historia, épica, persona, rol y tipo de servicio; número y título de la historia; nombre del rol y del tipo; fecha, minutos, tarifa, origen de la
tarifa, IVA, valor y `late`. En `project_charges`: los cuatro montos, la empresa (`id`, nombre y si cobra IVA) y `phases` (jsonb: una foto que nunca se consulta por campo, como `quoted_scope`). El nombre de la persona se
resuelve al leer, como en todo el módulo. El nombre de la fase de una línea sale de `phases`. `taxes[]` se recalcula de las líneas congeladas con la misma función.

Las líneas no se cargan con el agregado: la lista de cobros, la factura y el pago no las usan. No tienen llave foránea a la hora: anulado el cobro la hora se puede borrar, y la línea queda como historial.

### 2.6 Borrar y anular (CA-3)

- **Borrar el borrador:** suelta todas sus horas y borra la fila del cobro en el mismo guardado. Su número no se reutiliza.
- **Anular** (`POST …/void`, ya existe): además de lo de hoy, suelta las horas del cobro, si tiene. Las líneas congeladas se quedan y el detalle del anulado las sigue mostrando. No mira el tipo de cobro: uno de hito no
  tiene horas y no suelta nada.

### 2.7 Concurrencia

- **Hora en vuelo contra confirmar, borrar o anular:** `PUT`, `DELETE` y `PUT …/billable` dependen de la `Version` del registro, y aquí toda hora que queda o sale la sube. Gana una sola; la otra recibe 412
  `concurrency.conflict`. Por eso lo congelado y la versión salen de la misma lectura: leer dos veces dejaría congelar unos minutos y sostener otros.
- **Confirmar contra desmarcar, borrar o confirmar otra vez:** las separa la `Version` del cobro (412). No se toma el candado del consecutivo: aquí no nace ningún cobro (misma regla que `ChangeChargeAsync`).
- **Confirmar contra crear otro borrador:** mientras no hay commit, el borrador sigue abierto y crear responde 409; después, lo soltado ya es reclamable.
- **Borrar la Empresa mientras se confirma:** `ProjectsUnitOfWork` toma el candado compartido de `CompanyReferenceLock` por `ProjectCharge.BillingCompanyId`.
- **Lo que no se avisa:** editar una hora, una tarifa o un rol no sube la `Version` del borrador (spec 650, §2.10), así que confirmar congela lo que el borrador vale **en ese instante**, aunque la pantalla se haya
  leído antes. La respuesta trae lo congelado y, si no era lo esperado, se anula. Ver §2.10.

### 2.8 `billed` sale de lo congelado

`ListBilledGroupsAsync` se reemplaza por una suma en SQL del `value` de las líneas de cobros `Confirmed`, `Invoiced` o `Paid` del proyecto, agrupada por historia. La historia se lleva a su épica **de hoy**, igual que las
horas del borrador, para que las dos cifras de una fase hablen de lo mismo. Con esto `billed` deja de moverse con las tarifas.

### 2.9 Contrato

Base `/api/v1/tenants/{tenantId}/projects/{id}/charges/{chargeId}`, permiso `projects.billing.manage` (ruta y handler), `If-Match` con la `version` del cobro (428 sin él; `"0"` se rechaza). Orden común: 403, 422 `validation.failed`, 404
`projects.project.not_found`, 404 `projects.charge.not_found`, 412 `concurrency.conflict`, 422 `projects.charge.not_draft` y las reglas propias.

| Ruta | Cuerpo | Respuesta | Errores propios |
| --- | --- | --- | --- |
| `PUT …/lines` | `{ excludedEntryIds: guid[] }`, la lista completa; vacía vuelve a marcar todo | 200 con el detalle | 404 `projects.time_entry.not_found` si un id no es de este borrador (todo o nada) |
| `POST …/confirm` | sin cuerpo | 200 con el detalle congelado | 422 `projects.charge.empty` |
| `DELETE …` | sin cuerpo | 200 con el plan de cobro | — |
| `POST …/void` (ya existe) | `{ reason }` | 200 con el cobro | los de hoy; un borrador sigue en 422 `projects.charge.not_confirmed` |

- La misma lista de desmarcadas (sin importar orden ni repetidos) no sube la versión ni audita.
- `excludedEntryIds` ausente, con un id vacío o con más de 5.000 ids es 422 en ese campo.
- `GET …/charges/{chargeId}` de un cobro por horas confirmado, facturado, pagado o anulado responde sus líneas congeladas (`included: true`), `phases[]`, `taxes[]` y `billingCompany` congelados, y `unpriceable: []`.
- Auditoría: `projects.charge.lines_set`, `projects.charge.confirmed` y `projects.charge.deleted`, sólo con nombres de campos.

#### Desviaciones del contrato aprobado

El contrato no nombra estos detalles; ninguna cambia una ruta, un campo, un código ni un permiso aprobado.

- **D-1.** `PUT …/lines` y `POST …/confirm` responden `ProjectChargeDetailDto`; `DELETE` responde `ProjectBillingDto`: el cobro ya no existe y la pantalla vuelve al plan sin otro viaje.
- **D-2.** Errores existentes que también aplican: 404 `projects.charge.not_found`, 404 `projects.time_entry.not_found` y 422 `validation.failed` en `excludedEntryIds`.
- **D-3.** Confirmar puede responder 422 `projects.charge.company_required` (no hay empresa que congelar) y 422 `projects.billing.company_invalid` (la empresa se borró en ese instante). Los dos códigos ya existen.
- **D-4.** `allowedActions` de un borrador trae `EditLines`, `Confirm` y `Delete`. `Confirm` se ofrece también sin líneas incluidas: el agregado no conoce sus líneas y la pantalla sí.
- **D-5.** `lines[].included` pasa a decir la verdad y el detalle de lo confirmado sale de lo congelado; la forma no cambia.

### 2.10 Decisiones tomadas

- Decisión tomada: confirmar congela lo que el borrador vale en ese instante, sin avisar si cambió desde que se leyó; alternativa: que `confirm` reciba el total que vio la persona y responda 412 si difiere (suma un campo al contrato); se deshace con: agregar ese campo opcional.
- Decisión tomada: las horas no valorables no frenan la confirmación y se sueltan para el siguiente borrador; alternativa: exigir corregirlas o desmarcarlas; se deshace con: una condición en `ProjectCharge.Confirm`.
- Decisión tomada: lo desmarcado se guarda como lista de ids en el cobro; alternativa: una marca en cada registro de tiempo; se deshace con: dejar de leer la columna y agregar la marca.
- Decisión tomada: un id que no es del borrador es 404 y no se ignora; alternativa: ignorarlo; se deshace con: filtrar la lista en `SetLinesAsync`.
- Decisión tomada: las fases del cobro confirmado también se congelan; alternativa: calcularlas al leer o responder la lista vacía; se deshace con: no leer la columna `phases`.
- Decisión tomada: borrar el borrador deja un hueco en el consecutivo de los cobros; alternativa: dar el número al confirmar; se deshace con: mover `NextAsync` a la confirmación.
- Decisión tomada: `billed` cuenta la historia en su épica de hoy; alternativa: en la épica que tenía al confirmar; se deshace con: agrupar por `epic_id` de la línea.
- Decisión tomada: la cuenta bancaria no se congela, porque el detalle del cobro no la muestra; alternativa: copiarla también; se deshace con: tres columnas nuevas.
- Decisión tomada: un cobro anulado también impide borrar su Empresa, como las demás tablas de `CompanyUsageChecker`; alternativa: contar sólo los vivos; se deshace con: un filtro de estado en esa consulta.

### 2.11 Alternativas descartadas

- **Cambiar sólo el estado y seguir calculando al leer (el camino corto):** una tarifa nueva movería un cobro facturado. Rompe CA-2.
- **Congelar sólo los montos, sin líneas (corto):** el detalle confirmado quedaría vacío y `billed` seguiría con la tarifa de hoy.
- **Subir la `Version` sólo de las horas que salen (corto):** un `PUT` en vuelo editaría una hora ya cobrada sin que nadie reciba 412.
- **Soltar horas con `ExecuteUpdate` o SQL:** se salta la `Version` (`.claude/rules/projects.md`).
- **Anular sin soltar, porque `Voided` ya cuenta como sin cobrar (corto):** no cumple CA-3 y deja registros apuntando a un cobro muerto.
- **Líneas en jsonb:** `billed` las suma por SQL y `ProjectsUserReferenceProbe` las consulta por persona.
- **Subir la versión del borrador cada vez que cambia una hora:** descartada en la 650; acopla registrar tiempo con cobrar y no cubre tarifas, roles ni tipos de servicio.
- **Borrar el borrador dejándolo `Voided`:** el contrato dice borrar, y «Anulado» lleva motivo.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| --- | --- |
| `ExcludeEntries` (devuelve si cambió) y `Confirm` | `SetInvoice` y `Void` en `P.Domain/ProjectCharge.cs` |
| `CanEditLines`, `CanConfirm`, `CanDelete` | `CanVoid` en el mismo archivo, con su `Ignore` en `ProjectsDbContext` |
| `HoldTimeEntry` / `ReleaseTimeEntry` | `Project.ClaimTimeEntry` y `TimeEntry.Claim` |
| `ProjectChargeLine` y su tabla | `TimeEntry` y `ConfigureTimeEntry`; la cascada, `ConfigureAdvanceWaiver` (`ProjectsDbContext.cs`) |
| `excluded_entry_ids uuid[]` | `ExcludedProductIds` en `src/Modules/Catalog/Modules.Catalog.Infrastructure/Persistence/CatalogDbContext.cs` |
| `phases` jsonb | `QuotedScope` en `ConfigureProject` (`ProjectsDbContext.cs`) |
| Los tres handlers y sus endpoints | `SetProjectChargeInvoiceHandler` y `RemoveProjectChargePaymentHandler` en `P.Application/ProjectChargeInvoicePayment.cs` y sus rutas |
| Validador de una lista de ids | `SetTimeEntriesBillableValidator` en `P.Application/ProjectTimeBilling.cs`; el 404 todo o nada, su handler |
| Respuesta del `DELETE` | El handler de `PUT …/billing/settings` en `P.Application/ProjectBillingSettingsUpdate.cs` (usa `ProjectBillingComposer`) |
| Segunda fuente del candado de empresa | `BillingCompany` en `P.Infrastructure/Persistence/ProjectsUnitOfWork.cs` |
| Migración | `P.Infrastructure/Persistence/Migrations/20261223074412_AddProjectChargeDrafts.cs` |
| Carrera con una hora en vuelo | `AnEditInFlightLosesAgainstTheClaim` en `T.IntegrationTests/ProjectChargeDraftPersistenceTests.cs` |
| Carrera con el borrado de la empresa | `T.IntegrationTests/CompanyReferenceLockApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el `Up` no borra ni pisa datos; TDD con evidencia; 403 y nunca 404 entre empresas; BFF con el motivo en el DTO; auditoría en la misma transacción; editar los `.cs` con la herramienta de edición.
- `.claude/rules/projects.md`: «Lo que la rebanada de confirmar (651) tiene que hacer»; el borrador no guarda montos; quien cobra sube la `Version`; el estado de una hora vive en cuatro sitios (aquí no cambia ninguno); las `Can…` deciden y el
  composer sólo nombra; el dinero no llega al tablero.
- `.claude/rules/companies.md`: una tabla que nombra una empresa sin llave foránea entra en `CompanyUsageChecker` **y** en la unidad de trabajo.
- `.claude/rules/sql-entre-modulos.md`: la columna que lee `CompanyUsageChecker` se documenta y se amarra con prueba; `OrdersReportSource` lee los montos de `project_charges`.
- `.claude/rules/build-y-despliegue.md` y `.claude/rules/pruebas-y-entorno-local.md`: migración aditiva y pruebas filtradas.
- `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs`: Projects sólo referencia Tenancy. No se modifica.

## 5. Archivos

**Domain (`P.Domain`)**

- `ProjectChargeLine.cs` (nuevo): la línea congelada y su vuelta a `ChargeDraftLine`.
- `ProjectCharge.cs`: lo excluido, la empresa y las fases congeladas, `ExcludeEntries`, `Confirm`, `EnsureDraft` y las tres `Can…`.
- `ProjectChargeDraft.cs`: `Included` en la línea, lo excluido en `Compute` y `TaxesOf`.
- `TimeEntry.cs` y `Project.cs`: sostener y soltar.
- `ProjectsErrorCodes.cs`: `projects.charge.not_draft` y `projects.charge.empty`.

**Application (`P.Application`)**

- `ProjectChargeDraftWrites.cs` (nuevo): comandos, cuerpo, validador y los tres handlers.
- `ProjectCharges.cs`: `SetLinesAsync`, `ConfirmAsync`, `DeleteDraftAsync` y soltar horas en `VoidChargeAsync`.
- `ProjectChargeDraftReader.cs`: recibe horas ya leídas, pasa lo excluido y usa `billed` congelado.
- `ProjectChargeDrafts.cs`: el detalle de un borrador o de lo congelado.
- `ProjectChargeComposer.cs`: acciones `EditLines`, `Confirm` y `Delete`.
- `ProjectBillingDtos.cs`: los comentarios de `Included`, `AllowedActions` y el detalle.
- `ProjectsPorts.cs`: consultas nuevas; sale `BilledTimeGroup`.
- `ProjectsAuditActions.cs`: tres acciones.

**Infrastructure (`P.Infrastructure/Persistence`)**

- `ProjectsDbContext.cs`: columnas, tabla `project_charge_lines` e `Ignore` de las `Can…`.
- `Migrations/<fecha>_AddProjectChargeConfirmation.cs` (nuevo, con Designer y snapshot).
- `ProjectChargeRepository.cs`: líneas, `billed` por historia y `Remove`.
- `ProjectsRepositories.cs`: `ListByChargeForUpdateAsync`; sale `ListBilledGroupsAsync`.
- `ProjectsUnitOfWork.cs`: `ProjectCharge.BillingCompanyId` en el grupo de la empresa.
- `ProjectsTenantDataPurger.cs` y `ProjectsUserReferenceProbe.cs`: la tabla y la persona nuevas.

**Api y Bootstrapper**

- `P.Api/ProjectsEndpoints.cs`: las tres rutas.
- `B/Registration/ProjectsRegistration.cs`: handlers y validador.
- `B/CompanyUsageChecker.cs`: `projects.project_charges.billing_company_id`.

**Pruebas**

- `T.UnitTests`: `ProjectChargeConfirmationTests.cs`, `ProjectChargeDraftWritesHandlerTests.cs` y `SetProjectChargeLinesValidatorTests.cs` (nuevos); `ChargeDraftCalculatorTests.cs`, `TimeEntryBillingTests.cs`, `ProjectChargesHandlerTests.cs`,
  `ProjectsRoutesTests.cs` y `ProjectsTestDoubles.cs` (crecen).
- `T.IntegrationTests`: `ProjectChargeConfirmationApiTests.cs` y `ProjectChargeConfirmationPersistenceTests.cs` (nuevos); `ProjectChargeDraftPersistenceTests.cs` (sale `BilledTimeGroup`), `CompanyReferenceLockApiTests.cs`,
  `ProjectsTenantDataPurgerTests.cs`, `ProjectsUserReferenceProbeTests.cs` y `ProjectsApiHarness.cs`.
- `tests/Bootstrapper/Bootstrapper.UnitTests/CompanyUsageCheckerTests.cs`: la réplica y la fila nueva.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: la clave del validador nuevo. `MultiReplicaInventory.cs`: la línea citada de `ProjectCharges.cs`, si se corre.

**Docs:** `README.md`, `.claude/rules/projects.md`, `.claude/rules/companies.md`, `.claude/rules/sql-entre-modulos.md`. `docs/estado.md` no se toca en la rama.

## 6. Pasos

Cada paso es un commit y empieza por la prueba en rojo. Si el rojo es de compilación, basta la salida del build.

### Bloque 1 — Dominio y persistencia

**Paso 1. El cálculo con lo desmarcado (CA-1, CA-4).** Prueba: `ChargeDraftCalculatorTests`.

- `AnExcludedLineIsShownButDoesNotCount`: 90 y 20 min a 95.000 con 19 %, excluida la de 20 → dos líneas, la excluida con `Included` `false` y valor 31.666,67; base 142.500,00, IVA 27.075,00, total 169.575,00; `ThisCharge` de su fase 142.500,00.
- `ExcludingEverythingLeavesTheTotalInZero`: montos en 0 y `Taxes` vacío.

```csharp
// ChargeDraftLine suma `bool Included` al final.
public static ProjectChargeDraft Compute(IReadOnlyList<ClaimedHour> hours, IReadOnlySet<Guid> excluded, ProjectMemberRates rates,
    IReadOnlyDictionary<Guid, ChargeServiceType> serviceTypes, bool itemizesVat, DateOnly periodFrom, IReadOnlyList<ChargePhaseInput> phases);
public static IReadOnlyList<ChargeDraftTax> TaxesOf(IEnumerable<ChargeDraftLine> includedLines);
```

**Paso 2. Sostener y soltar una hora (CA-3).** Prueba: `TimeEntryBillingTests.HoldingAndReleasingAClaimedEntryRaiseItsVersion` (sostener deja `ChargeId`; soltar lo deja en `null` y la hora sigue facturable) y
`AnEntryOfAnotherChargeIsNeitherHeldNorReleased` (`InvalidOperationException`).

```csharp
public void HoldTimeEntry(TimeEntry entry, Guid chargeId, DateTimeOffset now);     // Project
public void ReleaseTimeEntry(TimeEntry entry, Guid chargeId, DateTimeOffset now);  // Project
```

**Paso 3. El agregado (CA-4, CA-5).** Prueba: `ProjectChargeConfirmationTests`.

- `ConfirmingFreezesAmountsCompanyAndPhasesAndReturnsOnlyTheIncludedLines`; queda `Confirmed`, con `Version` + 1 y sin excluidas.
- `ADraftWithoutIncludedLinesIsNotConfirmed`: todas desmarcadas, o sólo no valorables → `projects.charge.empty`, y nada cambió.
- `OnlyADraftIsEditedConfirmedOrDeleted`: los otros cuatro estados → `projects.charge.not_draft`.
- `APhaseOverItsEstimateIsConfirmedAndKeepsTheWarning`.
- `TheSameExclusionsInAnotherOrderDoNotRaiseTheVersion`.

```csharp
public sealed record ProjectChargeIssuer(Guid CompanyId, string Name, bool ChargesVat);
public bool ExcludeEntries(IReadOnlyCollection<Guid> entryIds, DateTimeOffset now);
public IReadOnlyList<ProjectChargeLine> Confirm(ProjectChargeDraft draft, ProjectChargeIssuer issuer, DateTimeOffset now);
public void EnsureDraft();
```

**Paso 4. Migración y persistencia.** Prueba: `ProjectChargeConfirmationPersistenceTests` contra Postgres: `TheFrozenChargeSurvivesTheRoundTrip`, `TheMigrationKeepsExistingChargesAndHours` (un borrador anterior queda con la lista vacía),
`DeletingADraftLeavesItsReleasedHours`, `BilledIsTheSumOfTheLinesOfLiveCharges` (recorre los cinco estados: sólo suman `Confirmed`, `Invoiced` y `Paid`; otro proyecto y otra empresa no) y `AnEditInFlightLosesAgainstAChargeWrite`
(dos scopes sobre la misma hora, sostener y soltar: el segundo guardado da `RequestConcurrencyException`). Además `ProjectsTenantDataPurgerTests` y `ProjectsUserReferenceProbeTests` con la tabla nueva. El `Up` sólo agrega:

- `project_charges`: `excluded_entry_ids uuid[] NOT NULL DEFAULT '{}'`, `billing_company_id uuid`, `billing_company_name varchar(160)`, `billing_charges_vat boolean` y `phases jsonb`, las cuatro últimas nulas.
- Tabla `project_charge_lines`, llave primaria (`charge_id`, `time_entry_id`), llave foránea a `project_charges` con `CASCADE` (el purgador de un pod viejo no conoce la tabla): `tenant_id`, `story_id`, `story_number`, `story_title varchar(2000)`,
  `epic_id` nula, `member_id`, `role_id`, `role_name varchar(80)`, `date`, `minutes`, `hourly_rate numeric(14,2)`, `rate_source varchar(16)`, `service_type_id`, `service_type_name`, `tax_percentage`, `value numeric(18,2)` y `late`.

```csharp
public sealed record BilledStory(Guid StoryId, decimal Value);
Task<IReadOnlyList<TimeEntry>> ListByChargeForUpdateAsync(Guid tenantId, Guid chargeId, CancellationToken ct);          // ITimeEntryRepository, con seguimiento
Task<IReadOnlyList<ProjectChargeLine>> ListLinesAsync(Guid tenantId, Guid chargeId, CancellationToken ct);    // IProjectChargeRepository, sin seguimiento
Task<IReadOnlyList<BilledStory>> ListBilledByStoryAsync(Guid tenantId, Guid projectId, CancellationToken ct); // IProjectChargeRepository
void AddLines(IReadOnlyList<ProjectChargeLine> lines);
void Remove(ProjectCharge charge);
```

**Paso 5. Borrar una empresa no deja cobros colgando.** Pruebas: `CompanyUsageCheckerTests` con `("projects.project_charges", "billing_company_id")` y `CompanyReferenceLockApiTests.ConfirmingWhileTheCompanyIsDeletedSavesNothing` (422
`projects.billing.company_invalid`, el cobro sigue en borrador y sus horas también).

### Bloque 2 — Las rutas

**Paso 6. Desmarcar (CA-1).** Pruebas: `SetProjectChargeLinesValidatorTests` (ausente, id vacío, 5.001 ids, lista vacía válida); `ProjectChargeDraftWritesHandlerTests` con el orden de errores de §2.9, `AnEntryOutsideTheDraftIsNotFoundAndNothingChanges` y
`TheSameListIsNotAudited`; integración `ProjectChargeConfirmationApiTests.UnmarkingALineTakesItOutOfTheTotal`: el proyecto cotizado de `ProjectChargeDraftsApiTests` sin la hora exenta pasa de 287.258,34 a 207.258,34, `exemptBase` 0, y con la lista vacía
vuelve al total inicial.

**Paso 7. Confirmar (CA-1, CA-2, CA-4, CA-5).** Pruebas:

- `ProjectChargeDraftWritesHandlerTests.ConfirmingRaisesTheVersionOfEveryHour` (la incluida, la desmarcada y la no valorable), `ConfirmingWithoutACompanyIsCompanyRequired`, orden de errores y una sola auditoría.
- Integración `WhatWasUnmarkedOrUnpriceableComesInTheNextDraft`: tras confirmar, otro borrador trae justo esas horas y `phases[0].billed` es 174.166,67.
- Integración `ChangingRatesRolesServiceTypesOrTheCompanyDoesNotMoveAConfirmedCharge`: proyecto en blanco, 60 min a 120.000 con 19 %; se confirma en 142.800, se cambian la tarifa a 200.000, el rol de la persona, el tipo de la historia y «cobra IVA», y
  el detalle y `GET …/billing` responden lo mismo; el siguiente borrador dice `billed` 120.000.
- Integración `PassingTheEstimateWarnsAndLetsConfirm`: 1.000 min a 95.000 sobre 1.520.000 → 104,17 %, `overEstimate` `true` antes y después, 200.
- Integración `ADraftWithEverythingUnmarkedIsEmpty` (422 `projects.charge.empty`) y `TwoConfirmationsAtOnceLeaveOne` (un 200 y un 412).

**Paso 8. Borrar y anular (CA-3).** Pruebas: unitarias de que las dos sueltan y suben la `Version` de cada hora, y de que anular un cobro de hito no toca ninguna; integración `DeletingTheDraftReleasesItsHours` (200 con el plan, sin el cobro, con
`CreateChargeDraft`, las horas en `Unbilled` y un borrador nuevo las trae) y `VoidingReleasesTheHoursAndKeepsTheLines` (las horas se pueden editar y borrar, y el detalle del anulado conserva sus líneas).

**Paso 9. El mismo camino que un hito (CA-6).** Integración `AConfirmedChargeIsInvoicedAndPaid`: confirmar, facturar, pagar; `totals.charged` y `totals.paid` en 120.000 (antes de IVA), y las acciones de cada estado son las de un hito. También las tres rutas en 403 (sin permiso y
desde otra empresa), 404, 412 y 428, `ADraftOffersEditLinesConfirmAndDelete` y `AConfirmedHourIsBilled` (editarla es 422 `projects.time_entry.billed`).

### Bloque 3 — Documentación

**Paso 10.** `README.md` y las tres reglas: contrato, qué se congela, `billed` desde las líneas, la segunda referencia a la empresa y el fin de los pendientes que la 650 dejó anotados. Se comprueba con `ValidationErrorKeyTests`, `ProjectsRoutesTests`,
`ProjectsLayerTests` y `.\scripts\test-feature.ps1 -DryRun`.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 1, 6, 7 |
| CA-2 | 3, 4, 7 |
| CA-3 | 2, 4, 8 |
| CA-4 | 1, 3, 7 |
| CA-5 | 3, 7 |
| CA-6 | 9 |

## 7. Atajos prohibidos

- Confirmar cambiando sólo el estado, o congelar montos sin líneas.
- Leer las horas dos veces al confirmar: una para calcular y otra para subir la `Version`.
- Soltar o sostener horas por SQL, `ExecuteUpdate` o confiando en el `SET NULL` de la llave foránea.
- Subir la `Version` sólo de las horas que salen.
- Recibir montos, tarifas o líneas en el cuerpo de `confirm`.
- Copiar la suma del IVA para lo congelado en vez de usar `TaxesOf`.
- Decidir las acciones mirando `Status` en el composer, o distinguir hito y horas con `Kind` para soltar.
- Agregar la empresa sólo a `CompanyUsageChecker` o sólo a la unidad de trabajo.
- Bloquear la confirmación por `overEstimate`.
- Probar las carreras con dobles: van contra Postgres.

Ningún atajo está aprobado en la tarjeta.

## 8. Lo que queda al criterio del implementador

- Cómo reparte los tipos en archivos y si `ProjectChargeWriter` separa sus escrituras de borrador en otra clase.
- El texto exacto de los mensajes (español, tuteando).
- La forma del núcleo común de `ChangeChargeAsync` para que un cambio pueda leer horas antes de guardar.
- El tope del nombre del tipo de servicio en la línea: el mismo que ya usa `ServiceType`.
- Los ayudantes de siembra de las pruebas; se pueden mover los de `ProjectChargeDraftsApiTests` al arnés.

Risk: medio. Es dinero congelado y toca `VoidChargeAsync`, que usan los hitos: sus pruebas siguen en verde sin cambiar lo que afirman. Durante el despliegue, un pod viejo muestra sin líneas un cobro por horas confirmado y calcula `billed` con la tarifa de hoy; si lo anula, sus
horas quedan apuntando al cobro anulado, que ya cuenta como sin cobrar.
