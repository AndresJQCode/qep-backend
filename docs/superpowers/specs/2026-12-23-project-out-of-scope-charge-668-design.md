# 668 — Proyectos: cobro de lo hecho fuera del alcance

- Tarjeta: 668, <https://trello.com/c/W9xR6rSw>. Rebanada 16 de 21.
- Rama: `feature/project-billing-lot-662`, desde `develop` `b97d86ca9`. Lote apilado: 725, 662, 664, **668**, 670, 672, 673, 676.

En las rutas de este documento, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects`
(`P.Domain/X.cs` es `src/Modules/Projects/Modules.Projects.Domain/X.cs`).

## 1. Qué y por qué

En un proyecto por cotización, lo que el cliente pidió de más se cobra aparte, por sus horas y con su aceptación.

Pedido del owner, literal: «agrupa todas las tarjetas que puedas trabajar en esta sesion y así correr un solo gate»
Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa 19 (CobroFueraAlcance)
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: ninguna

Criterios de aceptación (copiados de la tarjeta; el número es para citarlos):

- (CA-1) Sólo trae horas facturables y sin cobrar de historias fuera del alcance.
- (CA-2) Siempre exige que el cliente acepte, aunque el proyecto no use prefactura.
- (CA-3) Lo que se quita del borrador se puede volver a poner, y sale en el siguiente.
- (CA-4) El plan de pagos y sus porcentajes no cambian.
- (CA-5) En un proyecto por lo ejecutado responde 422: esas horas ya van en el corte.

Contrato aprobado por el owner (2026-12-22): bajo `/api/v1/tenants/{tenantId}/projects/{id}`, con `projects.billing.manage`.

- `POST …/charges/out-of-scope` → 201 con un borrador de `kind` `OutOfScope`. 422 `projects.charge.nothing_to_bill` y `projects.charge.mode_invalid`; 409 `projects.charge.draft_open`.
- `PUT …/charges/{chargeId}/lines` (rebanada 9, cambia): suma `note`, la nota para el cliente.
- Confirmar, enviar y responder usan las rutas de las rebanadas 9, 12 y 13.
- Lo que no cambia: el plan de pagos.

Fuera de esta rebanada: la fase opcional (670). Atajos aprobados por el owner: ninguno.

## 2. Diseño

### 2.1 Términos

- **Fuera del alcance cotizado** (`OutOfScope`) ya está en el glosario y no cambia.
- **Cobro** (`ProjectCharge`): lo que se le cobra al cliente de un **Proyecto** en un momento dado, antes y después de facturarlo. _Evitar:_ cuenta de cobro. nuevo

En este documento, «cobro por horas» es uno `Executed` u `OutOfScope`: los dos nacen de un borrador que reclama horas.

### 2.2 Depende de

- **662:** `ProjectPreInvoiceFigures`, el único sitio que decide las filas del PDF y de la página, y el DTO público, armado campo por campo. Aquí se le suma la nota.
- **664:** `CanInvoice(ProjectInvoiceGate)`. Este cobro puede llevar orden de compra y, si el proyecto la exige, también la necesita: sin código nuevo.
- La 670 no toca esto: une hitos al plan en `ProjectBillingPlanReader`, y este cobro no lee hitos. Las historias de una fase opcional agregada
  están dentro del alcance (`OutOfScope` en `false`), así que sus horas no salen aquí.
- La 673 cuenta con que este cobro confirmado lleve su `Base` antes de IVA y sólo horas de historias `OutOfScope`. Se cumple.

### 2.3 Lo verificado en el código

- `ProjectChargeKind.OutOfScope` ya existe y nadie lo escribe. `kind` se guarda por nombre, en `varchar(16)` y sin `CHECK`: un pod viejo lo sabe leer.
- `ProjectStory.OutOfScope` se fija al crear la historia y no cambia. Sólo es `true` en una historia agregada a un proyecto con cotización.
- Un proyecto en blanco siempre es `Executed`. `Fixed` implica cotización.
- El borrador por horas (650 y 651) hace casi todo: candado del consecutivo, reclamo que sube la `Version` de cada hora, montos calculados al leer, desmarcar, confirmar, borrar y anular.
- `ProjectAdvance.FundsOf` devuelve `null` si el proyecto no es `Executed`: este cobro no descuenta anticipo, sin código nuevo.
- `ProjectChargeDraftReader.PhasesOf` compara lo cobrado con lo estimado de la cotización. Aplicado a horas fuera del alcance, avisaría «pasaste el estimado» de una fase que no las incluía.
- `IX_project_charges_open_draft` es de cualquier `kind`: un borrador abierto por proyecto.
- El corte mensual salta los proyectos `Fixed`, y la vista de horas sin cobrar también. Ninguno compite por estas horas.

**Quién mira el `kind`** (búsqueda en `src`):

| Sitio | Qué pasa con `OutOfScope` |
| --- | --- |
| `ProjectPreInvoicePdfMapper` (tras la 662, `ProjectPreInvoiceFigures`): `Kind == Executed` | **Se corrige:** saldría una sola fila con el concepto, sin horas ni IVA por tasa. |
| `ProjectChargeComposer.IsLatestOfItsOwn` | Cae en `_ => null`: un anulado no ofrece `Charge`. Correcto: se arma otro borrador. |
| `ProjectChargeSet.LatestOfSupport` y `FindLatestOfSupportAsync` | Filtran `Support`. Correcto. |
| `IX_project_charges_live_support` | Filtra `Support`. Correcto. |
| `OrdersReportSource` (SQL en Bootstrapper) | **No filtra por `kind`:** un cobro facturado entra solo como venta de origen `Project`. No cambia; se fija con una prueba. |
| `CompanyUsageChecker` | Mira `billing_company_id`. Correcto. |
| `ProjectBillingComposer` | Suma por estado. `charged` y `paid` lo incluyen; `agreed` y `pending`, no (§2.7). |

### 2.4 Piezas

| Pieza | Capa | Qué hace |
| --- | --- | --- |
| `ProjectCharge.StartOutOfScopeDraft` | `P.Domain` | El borrador de este tipo: sin período. |
| `ProjectCharge.RequiresPreInvoice` | `P.Domain` | Cuándo un cobro pide aceptación. |
| `ProjectCharge.ClientNote` y `SetClientNote` | `P.Domain` | La nota para el cliente. |
| `CreateOutOfScopeChargeCommand` y su handler | `P.Application` | La ruta nueva. |
| `ProjectChargeWriter.CreateDraftAsync` (crece) | `P.Application` | El mismo camino para los dos borradores. |
| `ITimeEntryRepository.ListClaimableAsync` (crece) | `P.Application`, adaptador en `P.Infrastructure` | Suma «sólo fuera del alcance». |
| Migración `AddProjectChargeClientNote` | `P.Infrastructure` | Una columna. |

### 2.5 El borrador (CA-1, CA-3, CA-5)

```csharp
// P.Domain/ProjectCharge.cs — comparte el cuerpo con StartDraft
public static ProjectCharge StartOutOfScopeDraft(
    Guid tenantId, Guid projectId, long number, string concept, string currency, Guid? createdByMemberId, DateTimeOffset now);
public bool IsByHours { get; }     // Kind es Executed u OutOfScope

// P.Application/ProjectCharges.cs — lo que cambia entre los dos borradores
internal sealed record ProjectDraftSpec(ProjectChargeKind Kind, string Currency, DateOnly Through, DateOnly? PeriodFrom);

// P.Application/ProjectsPorts.cs — sin valor por defecto: quien llama dice qué horas quiere
Task<IReadOnlyList<TimeEntry>> ListClaimableAsync(
    Guid tenantId, Guid projectId, DateOnly through, bool outOfScopeOnly, CancellationToken cancellationToken);
```

- **Las horas.** Facturables, sin cobro vivo y hasta hoy en la zona de la empresa, de historias con `OutOfScope`. El filtro va en la **misma** consulta que ya
  existe, con un `EXISTS` sobre `project_stories`: la regla del estado vive en cuatro sitios y no nace un quinto. Las que no se pueden valorar también se
  reclaman y salen en `unpriceable`, como en el corte.
- **Sin período.** `periodFrom` y `periodTo` van en `null`: no hay corte, es todo lo pendiente. Por eso ninguna línea sale `late`.
- **Concepto:** `Fuera del alcance cotizado`.
- **El candado, el orden y la auditoría** son los de `CreateDraftAsync`: transacción, consecutivo, y ya con el candado el borrador abierto y las horas.
- **Desmarcar y volver a marcar** es la lista completa de `PUT …/lines`, sin cambios. Al confirmar, las desmarcadas se sueltan y salen en el siguiente borrador. Anular el cobro o borrar el borrador suelta todas.
- **La tarifa** es la de siempre: la cotizada del rol, congelada, o la de la configuración en la moneda del proyecto. **El IVA**, por tipo de servicio.
- **Las fases.** `ProjectChargeDraftReader` pasa `Estimated` en `null` para un cobro `OutOfScope`: sin porcentaje ni aviso de estimado. La fila de la fase se conserva con lo cobrado, y se congela igual al confirmar.

### 2.6 Siempre con aceptación (CA-2)

La regla entra por el agregado, en un solo sitio:

```csharp
// P.Domain/ProjectCharge.cs
public bool RequiresPreInvoice(bool enabled) => enabled || Kind == ProjectChargeKind.OutOfScope;
```

`enabled` es la opción real de los ajustes; nadie le pasa `true` «para este tipo». La usan:

- `CanInvoice(gate)`, con `RequiresPreInvoice(gate.PreInvoiceRequired)`: sin prefactura `Accepted`, facturar es 422 `projects.charge.pre_invoice_not_accepted`.
- `CanGeneratePreInvoice(enabled)` y su error: después de que el cliente pida cambios se puede generar otra con la opción apagada, y `projects.pre_invoice.not_enabled` no le aplica.
- `ProjectPreInvoiceGenerator.CreateIfRequiredAsync`, que hoy pregunta por la opción antes de pedir el número: pregunta `charge.RequiresPreInvoice(...)`. Así confirmar genera la prefactura, en la misma transacción.

Enviar, responder a mano y responder por el enlace ya deciden por el estado de la prefactura, no por la opción: no cambian. Apagar la opción con un cobro de
estos esperando respuesta **no** lo deja facturar, a diferencia de los demás. La cuenta sale de donde siempre, y si falta se elige en los ajustes.

### 2.7 El plan de pagos no cambia (CA-4)

Este cobro no tiene hito, así que `milestones[]`, sus porcentajes, `support`, `agreed` y `pending` no se mueven. `charged` y `paid` suman todos los cobros por
estado y lo incluyen: es dinero cobrado de verdad, y `charged` puede superar a `agreed`. El comentario de `ProjectBillingTotalsDto` lo dice.

`allowedActions` del plan suma `CreateOutOfScopeCharge` si el proyecto es `Fixed`, tiene alguna historia fuera del alcance (`Project.OutOfScopeCount`) y no hay
borrador abierto. Como `CreateChargeDraft`, no promete que haya horas: sin ellas la ruta responde `nothing_to_bill`.

### 2.8 La nota para el cliente

`note` es del cobro, no del envío: se escribe en el borrador y queda congelada al confirmar.

- **Escribir.** `SetProjectChargeLinesRequest` suma `string? Note = null`. **Ausente o `null` conserva la guardada; vacía o en blanco la borra.** El frontend
  viejo no la manda, y con «reemplaza» la perdería cada vez que alguien desmarca una hora. Hasta 500 caracteres recortados y sin carácter nulo; clave `note`.
  Vale para cualquier borrador, también el del corte: la ruta es la misma.
- `SetLinesAsync` cambia las dos cosas en un guardado y audita `projects.charge.lines_set` sólo con los campos que cambiaron (`excludedEntryIds`, `note`). Si nada cambió, ni versión ni auditoría.
- **Leer.** `ProjectChargeDto` suma `note`, `null` si no hay.
- **Que le llegue al cliente.** Sale en la página pública (`preInvoice.note`) y en el correo: el envío usa la nota de su cuerpo y, si no trae, la del cobro. El PDF no la lleva.

### 2.9 Contrato

`POST …/charges/out-of-scope`, sin cuerpo y sin `If-Match`: 201 con `ProjectChargeDetailDto` y `Location: …/charges/{chargeId}`.

Orden de errores: 403; 404 `projects.project.not_found`; 422 `projects.charge.mode_invalid` si el proyecto no es `Fixed`, también en blanco; 422
`projects.charge.company_required`; y bajo el candado 409 `projects.charge.draft_open` (con `chargeId`) y 422 `projects.charge.nothing_to_bill`. 412 si una hora
cambió en ese instante. Funciona con el proyecto pausado.

`company_required` no debería darse en un proyecto con cotización, que siempre trae empresa; se conserva porque es la misma comprobación de
`POST …/charges/drafts` y confirmar la repite. Un proyecto `Fixed` sigue en `mode_invalid` en `POST …/charges/drafts`.

#### Desviaciones del contrato

- **D-1. Acción nueva `CreateOutOfScopeCharge`** en `allowedActions` del plan. La pantalla no puede deducir si hay historias fuera del alcance desde `GET …/billing`.
- **D-2. `ProjectChargeDto` suma `note`,** y el cuerpo público de la 662, `preInvoice.note`. Sin lo primero el formulario no puede mostrar lo guardado; sin lo segundo la nota «para el cliente» no le llega.
- **D-3. `POST …/pre-invoice/send` sin nota usa la del cobro.** Con una propia, manda la propia.
- **D-4. 422 `validation.failed` en `note`** al pasar de 500 caracteres o traer un carácter nulo.

### 2.10 Concurrencia, permisos, purga

| Carrera | Qué pasa |
| --- | --- |
| Dos `POST …/out-of-scope` a la vez | La segunda espera el candado, ve el borrador y es 409. Red: `IX_project_charges_open_draft`. |
| Editar o borrar una hora mientras se reclama | La `Version` de la hora: gana una, la otra 412. |
| Una historia nueva mientras se crea | Su hora entra o no según el orden. Si entra y el proyecto en memoria no la conoce, `ProjectChargeDraftReader` ya lo relee. |
| Dos confirmaciones, o confirmar y borrar | Como en la 651. |

- **Permiso:** `projects.billing.manage`, en la política y otra vez en el handler. Otra empresa, 403.
- **Purga y sondas:** nada. No hay tabla nueva ni columna con membresías, clientes, empresas o archivos.
- **Auditoría:** `projects.charge.created` con los campos del borrador, sin `periodFrom` ni `periodTo`. Lo demás ya existe.

### 2.11 Migración `AddProjectChargeClientNote`

El `Up` sólo agrega `projects.project_charges.client_note varchar(500) NULL`. No borra, no altera ni corre SQL.

**Convivencia.** Un pod viejo lee estos cobros, porque el valor del enum ya existe. Durante el despliegue podría confirmar uno sin generar su prefactura (los
nuevos ofrecen generarla), facturarlo sin aceptación o ignorar la nota. Nadie los crea hasta que salga el frontend, que va después del backend.

**Frontend viejo ante el `kind` nuevo** (comprobado en su `develop`): la fila sale en el historial con su concepto, estado y montos; el enlace al detalle sólo lo
dibuja para `Executed`, y las acciones que no conoce no las dibuja. No se rompe, y desde ahí no se puede crear ninguno. La pantalla es la tarjeta `[frontend]` que se
crea al cerrar.

### 2.12 Decisiones tomadas

Decisión tomada: el cobro trae todas las horas pendientes hasta hoy y no lleva período; alternativa: pedir una fecha como en el corte; se deshace con: un cuerpo opcional con `through`.
Decisión tomada: no se compara con lo estimado de la fase; alternativa: mostrar el estimado de la cotización, que no incluía ese trabajo; se deshace con: quitar la condición por `Kind` en `ProjectChargeDraftReader`.
Decisión tomada: apagar la prefactura del proyecto no libera un cobro fuera del alcance; alternativa: exigir la aceptación sólo al nacer; se deshace con: editar `RequiresPreInvoice`.
Decisión tomada: `note` ausente o `null` conserva la guardada y vacía la borra; alternativa: que reemplace siempre; se deshace con: quitar la condición en `SetLinesAsync`.
Decisión tomada: la nota vale para cualquier borrador por horas; alternativa: sólo para lo fuera del alcance; se deshace con: una comprobación de `Kind` en `SetClientNote`.
Decisión tomada: la nota va en la página y en el correo, no en el PDF; alternativa: imprimirla; se deshace con: un campo más en `ProjectPreInvoicePdfDocument` y en su plantilla.
Decisión tomada: `charged` y `paid` incluyen este cobro aunque `agreed` no; alternativa: un total aparte; se deshace con: filtrar por `Kind` en `ProjectBillingComposer`.
Decisión tomada: la acción `CreateOutOfScopeCharge` se ofrece si hay historias fuera del alcance, sin contar sus horas; alternativa: consultar las horas en cada `GET …/billing`; se deshace con: esa consulta en el composer.

No es reversible con un solo commit el contrato de D-1 a D-4. Se decide aquí por la regla del 2026-12-06 de `CLAUDE.md` y se nombra para «Code Review».

### 2.13 Alternativas descartadas

- **Camino corto: guardar `preInvoiceEnabled` en `true` al crear este cobro.** Cambiaría los hitos del proyecto.
- **Camino corto: pasar `true` a `CanInvoice` desde el escritor si el cobro es de este tipo.** El composer, el generador y la factura electrónica lo olvidarían.
- **Camino corto: copiar `CreateDraftAsync` y `ListClaimableAsync`.** Dos caminos para reclamar horas y un quinto sitio de la regla del estado.
- **Filtrar las horas en memoria con las historias del proyecto cargado.** El proyecto se lee antes del candado.
- **Aceptar estos cobros en `POST …/charges/drafts` con un `kind`.** El contrato aprobado pide su ruta, y ésa exige `through`.
- **Dejar un borrador abierto por `kind`.** Un proyecto `Fixed` sólo tiene este tipo y uno `Executed` sólo el otro: el índice actual alcanza.
- **Un hito nuevo en el plan.** Es lo que hace la 670; aquí el criterio pide que el plan no cambie.

## 3. Código a imitar

| Pieza | Archivo del repo que hace lo mismo |
| --- | --- |
| Comando, handler y orden de errores | `CreateProjectChargeDraftHandler` en `P.Application/ProjectChargeDrafts.cs` |
| Alta bajo el candado | `CreateDraftAsync` y `ReadDraftSourceAsync` en `P.Application/ProjectCharges.cs` |
| Fábrica del borrador | `ProjectCharge.StartDraft` en `P.Domain/ProjectCharge.cs` |
| Filtro sobre la historia en la consulta | `ListByProjectAsync` en `P.Infrastructure/Persistence/ProjectsRepositories.cs` |
| Regla del cobro que recibe la opción de los ajustes | `CanGeneratePreInvoice` en `P.Domain/ProjectCharge.cs` |
| Nota recortada, vacía a `null` | `NormalizePaymentNote`, mismo archivo; su regla, `SetProjectChargePaymentValidator` en `P.Application/ProjectChargeInvoicePayment.cs` |
| Campo que se conserva si falta | `PreInvoiceEnabled` en `P.Application/ProjectBillingSettingsUpdate.cs` |
| Auditar sólo lo que cambió | `ChangedFields`, mismo archivo |
| Ruta que responde 201 con el detalle | `CreateChargeDraftAsync` en `P.Api/ProjectsEndpoints.cs` |
| Migración de una columna nula | `20261223162043_AddPreviousCutBeforeChange.cs` |
| Pruebas de punta a punta | `T.IntegrationTests/ProjectChargeDraftsApiTests.cs` y `ProjectChargeConfirmationApiTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: el `Up` no borra; TDD con evidencia; no inventar; BFF con el motivo en el DTO; texto libre con validador; 403 y nunca 404 para otra empresa.
- `.claude/rules/projects.md`: el borrador no guarda montos; la regla del estado de una hora vive en cuatro sitios; reclamar sube la `Version` de la hora, nunca por `UPDATE`; el candado va antes de leer; confirmar congela; las `Can…` deciden y el composer nombra; la aceptación se comprueba sólo en `CanInvoice`, con la opción real; el PDF no calcula montos.
- `.claude/rules/sql-entre-modulos.md`: `OrdersReportSource` lee `project_charges` por nombre; no se renombra nada.
- `.claude/rules/build-y-despliegue.md` y `.claude/rules/pruebas-y-entorno-local.md`.
- `tests/ArchitectureTests/ArchitectureTests/ProjectsLayerTests.cs`: no se modifica.

## 5. Archivos

**`P.Domain`**

- `ProjectCharge.cs`: la fábrica, `IsByHours`, `RequiresPreInvoice`, `ClientNote` y `SetClientNote`; el comentario de `ProjectChargeKind` deja de decir que nadie escribe `OutOfScope`.

**`P.Application`**

- `OutOfScopeCharges.cs` (nuevo): el comando y su handler.
- `ProjectCharges.cs`: `ProjectDraftSpec` y el camino compartido; el concepto.
- `ProjectChargeDrafts.cs`: llama con su `ProjectDraftSpec`.
- `ProjectChargeDraftReader.cs`: sin estimado para `OutOfScope`.
- `ProjectChargeDraftWrites.cs`: `Note` en el cuerpo, el validador y `SetLinesAsync`.
- `ProjectPreInvoices.cs`: el generador pregunta al cobro.
- `ProjectPreInvoiceSending.cs`: la nota del cobro si el envío no trae.
- `ProjectPreInvoiceFigures.cs`: filas por hora para los dos tipos.
- `PublicProjectPreInvoiceDtos.cs` y `PublicProjectPreInvoiceMapper.cs`: `note`.
- `ProjectChargeComposer.cs` y `ProjectBillingDtos.cs`: `note` y los comentarios de `Kind`, `PeriodFrom` y los totales.
- `ProjectBilling.cs`: la acción.
- `ProjectsPorts.cs`: el parámetro de `ListClaimableAsync`.

**`P.Infrastructure`, `P.Api` y Bootstrapper**

- `Persistence/ProjectsRepositories.cs`: el filtro. `Persistence/ProjectsDbContext.cs`: la columna y el `Ignore` de `IsByHours`.
- `Persistence/Migrations/<fecha>_AddProjectChargeClientNote.cs` (nuevo, con Designer) y `ProjectsDbContextModelSnapshot.cs`.
- `P.Api/ProjectsEndpoints.cs`: la ruta. `src/Bootstrapper/Registration/ProjectsRegistration.cs`: el handler.

**Pruebas**

- `T.UnitTests/OutOfScopeChargeTests.cs` y `OutOfScopeChargeHandlerTests.cs` (nuevos).
- `T.UnitTests/SetProjectChargeLinesValidatorTests.cs`, `ProjectChargeDraftWritesHandlerTests.cs`, `SendProjectPreInvoiceHandlerTests.cs`, `ProjectBillingHandlerTests.cs`, `ProjectPreInvoicePdfMapperTests.cs` y `PublicProjectPreInvoiceMapperTests.cs`: casos nuevos.
- `T.UnitTests/ProjectsTestDoubles.cs`: el parámetro en el doble de las horas.
- `T.IntegrationTests/OutOfScopeChargeApiTests.cs` (nuevo); `ProjectChargeDraftPersistenceTests.cs` y `ProjectsMigrationTests.cs`: casos nuevos.
- `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/OrdersReportProjectApiTests.cs`: un caso.
- `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt`: `note` en `SetProjectChargeLinesValidator`. `MultiReplicaInventory.cs`, sólo las líneas citadas de `ProjectCharges.cs` que se corran.

**Documentos**

- `README.md`: sección «Cobro fuera del alcance (tarjeta 668)», y lo que cambia en `PUT …/lines`, el envío y la página pública.
- `.claude/rules/projects.md`: una regla (siempre pide aceptación por `RequiresPreInvoice`; sin período ni estimado; `ListClaimableAsync` lleva el filtro y sigue siendo el cuarto sitio; «por horas» es `IsByHours`, nunca `Kind == Executed`).

## 6. Pasos

Cada paso es un commit y empieza por la prueba en rojo. Si el rojo es de compilación, basta la salida del build.

### Bloque 1 — El borrador

**Paso 1. El agregado (CA-2).** `OutOfScopeChargeTests`:

- `ItIsBornAsADraftWithoutAPeriod`: `Kind` `OutOfScope`, `Draft`, montos en 0, `PeriodFrom` y `PeriodTo` nulos, `IsByHours` `true`.
- `ItAlwaysNeedsAnAcceptedPreInvoice`: confirmado y con la opción **apagada**: sin prefactura, `Generated`, `ChangesRequested` y `Voided`, facturar es `projects.charge.pre_invoice_not_accepted`; `Accepted`, `Invoiced`.
- `AnotherPreInvoiceCanBeGeneratedWithTheOptionOff`: después de `ChangesRequested`, generar da otra; en un hito, con la opción apagada, sigue `projects.pre_invoice.not_enabled`.
- `TheNoteIsTrimmedAndAnEmptyOneRemovesIt`: `"  Filtro por sede  "` queda recortada; `"   "`, `null`; la misma nota devuelve `false`; un cobro confirmado es `projects.charge.not_draft`.

**Paso 2. Las horas (CA-1).** `ProjectChargeDraftPersistenceTests.OnlyOutOfScopeHoursCanBeClaimedWhenAsked`: una historia dentro del alcance y otra fuera, cada una con
una hora libre; la de fuera, además, con una no facturable, una en un borrador, una facturada, una de un cobro anulado y una posterior a la fecha. Con el
filtro salen la libre y la del anulado de la historia de fuera; sin él, también la libre de la de dentro.

**Paso 3. La ruta (CA-1, CA-5).**

- `OutOfScopeChargeHandlerTests.TheErrorsComeInTheOrderOfTheContract`: 403, 404, `mode_invalid` (`Executed` y en blanco), 409 con el `chargeId` y `nothing_to_bill`.
- `OutOfScopeChargeHandlerTests.ItLeavesOneAuditEntry`: `projects.charge.created` sin nombres de período.
- `OutOfScopeChargeApiTests.TheDraftBringsOnlyWhatWasAskedOutsideTheScope`: proyecto `Fixed` en COP con «Desarrollo» cotizado a 95.000; historia nueva gravada al 19 % con 90 minutos y una cotizada con 60. 201, `kind` `OutOfScope`, una línea, base 142.500, IVA 27.075, total 169.575, período `null`, `advance` `null`, y la fila de la fase con `estimated` y `percent` en `null` y `overEstimate` en `false`.
- `OutOfScopeChargeApiTests.WithoutThePermissionOrFromAnotherCompanyItIs403`.

### Bloque 2 — La nota, la aceptación y lo que ve el cliente

**Paso 4. Migración y nota (CA-3).**

- `ProjectsMigrationTests.TheClientNoteUpOnlyAddsANullableColumn`.
- `SetProjectChargeLinesValidatorTests`: 501 caracteres y un carácter nulo, `note`; `null`, vacía y 500 pasan.
- `ProjectChargeDraftWritesHandlerTests.AnAbsentNoteKeepsTheSavedOne`: un cuerpo sin `note` desmarca y conserva; con `""` la borra; la auditoría lleva sólo los campos que cambiaron; repetir lo mismo no audita ni sube la versión.

**Paso 5. Confirmar y aceptar (CA-2, CA-3, CA-4).** `OutOfScopeChargeApiTests`:

- `ConfirmingGeneratesItsPreInvoiceAndOnlyTheAcceptedOneIsInvoiced`: con la opción apagada, confirmar trae `preInvoice` `Generated` y no ofrece `Invoice`; facturar es 422; aceptada a mano, 200 `Invoiced`.
- `WhatWasTakenOutCanComeBackOrGoesToTheNextOne`: desmarcar una de dos horas y volver a marcarla devuelve el total; desmarcada y confirmado, el siguiente borrador trae sólo ésa.
- `ThePaymentPlanDoesNotMove`: `milestones`, `support`, `agreed` y `pending` de `GET …/billing` son iguales antes y después de confirmar y facturar; `charged` sube en 142.500.
- `ProjectBillingHandlerTests.TheOutOfScopeChargeIsOfferedOnlyWhenItCanBeMade`: `Fixed` con una historia fuera del alcance, sí; sin historias así, con un borrador abierto o en `Executed`, no.

**Paso 6. Lo que ve el cliente.**

- `ProjectPreInvoicePdfMapperTests.AnOutOfScopeChargeListsItsHours`: una fila por hora y el IVA por tasa, sin período.
- `PublicProjectPreInvoiceMapperTests.TheNoteOfTheChargeIsShown`: con nota y con `null`; `showsHours` `true`.
- `SendProjectPreInvoiceHandlerTests.WithoutItsOwnNoteTheEmailCarriesTheOneOfTheCharge`: sin nota, la del cobro; con una propia, la propia.
- `OrdersReportProjectApiTests.AnOutOfScopeChargeIsASaleOfTheProject`: facturado, sale en `/reports/orders` con origen `Project` y sus montos. Nace en verde: fija que el SQL no filtra por `kind`.

**Paso 7. Documentos.** `README.md` y la regla. Se comprueba con `ProjectsLayerTests`, `MultiReplicaInventoryTests` y `ValidationErrorKeyTests`; el gate lo
corre la sesión que cierra la rama.

| Criterio | Prueba principal | Pasos |
| --- | --- | --- |
| CA-1 | `OnlyOutOfScopeHoursCanBeClaimedWhenAsked`, `TheDraftBringsOnlyWhatWasAskedOutsideTheScope` | 2, 3 |
| CA-2 | `ItAlwaysNeedsAnAcceptedPreInvoice`, `ConfirmingGeneratesItsPreInvoiceAndOnlyTheAcceptedOneIsInvoiced` | 1, 5 |
| CA-3 | `WhatWasTakenOutCanComeBackOrGoesToTheNextOne` | 5 |
| CA-4 | `ThePaymentPlanDoesNotMove` | 5 |
| CA-5 | `TheErrorsComeInTheOrderOfTheContract` | 3 |

## 7. Atajos prohibidos

- Decidir «siempre pide aceptación» fuera de `ProjectCharge.RequiresPreInvoice`, o pasar un `true` fijo por el tipo de cobro.
- Activar la opción del proyecto para que este cobro la use.
- Copiar el alta del borrador, la consulta de horas o el cálculo en vez de parametrizar los que hay.
- Darle a `outOfScopeOnly` un valor por defecto para no tocar las llamadas.
- Reclamar horas por SQL o `ExecuteUpdate`, sin subir su `Version`.
- Leer las horas o el borrador abierto antes del candado.
- Comparar con `Kind == Executed` para saber si un cobro es por horas.
- Agregar un filtro por `kind` al informe de ventas.
- Tratar `note` ausente como «borrar».
- Poner la nota en la auditoría o en un log.
- Sumar este cobro a `agreed`, a `pending` o al plan de hitos.

Ningún atajo está aprobado en la tarjeta.

## 8. Lo que queda al criterio del implementador

- La forma exacta de `ProjectDraftSpec` y cómo comparten cuerpo las dos fábricas, mientras haya un solo camino que reclame horas.
- Si `SetLinesAsync` sube la `Version` una o dos veces cuando cambian las horas y la nota juntas: es un token, no un conteo.
- Los textos en inglés de los errores y en español de las validaciones, tuteando.
- Los ayudantes de siembra y la posición de los campos nuevos en los DTO.

Risk: medio. Toca el alta del borrador, que también usa el corte mensual, y la regla de la prefactura. Lo mitigan las pruebas de la 650, la 651, la 653 y la 658,
que siguen en verde con los mismos valores, y que nada cambia en un proyecto sin historias fuera del alcance.
