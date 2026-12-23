# 645 — Proyectos: equipo con rol y tarifa

- Tarjeta: <https://trello.com/c/BfKUUEmv>
- Rama: `feature/project-team-645`, desde `develop` `75009eda7` (ya trae la 643, que la bloqueaba).
- Rebanada 7 de 21 de la necesidad del cobro de proyectos.

En las rutas de este documento, `P` es `src/Modules/Projects` y `T` es `tests/Modules/Projects`.

## 1. Qué y por qué

Pedido, literal de la tarjeta:

> 645 - [backend] Proyectos: equipo con rol y tarifa
>
> Qué y por qué. Para valorar una hora hay que saber qué rol cumple esa persona en el proyecto. El rol fija la tarifa.
>
> Contrato aprobado por el owner (2026-12-22, https://trello.com/c/fU1UAO7s): bajo `/api/v1/tenants/{tenantId}`, todo propuesto.
>
> - `GET /projects/{id}/team` con `projects.read`: `memberId`, `name`, `roleId`, `roleName`, `hourlyRate`, `rateSource` (`Quoted`, `Settings`).
>   `hourlyRate` `null` = quien consulta no tiene `projects.billing.manage`; `roleId` `null` = registró tiempo y todavía no tiene rol.
> - `PUT /projects/{id}/team` {`members[]`: `memberId`, `roleId`} con `projects.billing.manage` e `If-Match` sobre la versión de `GET …/billing`.
> - Errores: 422 `projects.team.role_invalid` y `projects.team.member_not_eligible`; 412 `concurrency.conflict` y 428.
> - Lo que no cambia: los roles y tarifas de la configuración.
>
> Criterios de aceptación:
>
> - (CA-1) La tarifa de un rol cotizado es la congelada en la cotización, aunque cambie la configuración (`Quoted`).
> - (CA-2) Un rol que no se cotizó, y todo proyecto en blanco, usan la tarifa de la configuración (`Settings`).
> - (CA-3) Quien registró tiempo aparece aunque nadie le haya puesto rol.
> - (CA-4) Sin `projects.billing.manage` ninguna tarifa viaja en la respuesta.
>
> Fuera de esta rebanada: el valor de las horas (8) y el costo por hora (18).

Prototipo: <https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL>, mesa 15 (Cobros, «Equipo y roles»).
Necesidad: <https://trello.com/c/fU1UAO7s>
Evidencia: API

Habilita la [frontend] 646 (<https://trello.com/c/AIqB0qUu>): selector de rol por persona, tarifa resultante, marca de tarifa cotizada, aviso a
quien no tiene rol y «recarga» ante un 412. Las rebanadas 8, 9 y 18 se apoyan en la forma que se fija acá; no se construyen.

## 2. Diseño

**Términos.**

- **Equipo del proyecto** (`ProjectTeam`): personas de un **Proyecto** con el **Rol** que cumplen en él. _nuevo_
- **Tarifa** (`HourlyRate`): valor de venta de una hora de un **Rol**. _cambia: se distingue del Costo por hora_

### Las rutas

`GET /projects/{id}/team` y `PUT /projects/{id}/team` responden el mismo cuerpo, `200`:

```json
{
  "members": [
    { "memberId": "…", "name": "Lina Líder", "roleId": "…", "roleName": "Desarrollo", "hourlyRate": 95000, "rateSource": "Quoted" },
    { "memberId": "…", "name": "Walter Trabajador", "roleId": null, "roleName": null, "hourlyRate": null, "rateSource": null }
  ],
  "version": 1
}
```

- **`version` es un agregado al contrato.** Es el mismo número que `version` de `GET …/billing`, el que pide `If-Match`. Sin él, la pantalla
  que lee el equipo y después vuelve a pedir el plan mandaría una versión más nueva que el equipo que está mostrando, y pisaría en silencio lo
  que guardó otra persona. No viaja como `ETag`: `GET …/billing` tampoco lo pone y CORS no lo expone a la SPA.
- **Quién sale.** Los que tienen rol guardado más los que registraron tiempo en el proyecto. Un cronómetro corriendo no cuenta: todavía no es un
  registro. Una persona elegible sin rol y sin tiempo no sale; el selector la toma de `GET /projects/members`.
- **Orden.** Por nombre, sin distinguir mayúsculas, y luego por `memberId`, como `GET /projects/members`. Sin nombre: «Sin nombre»
  (`ProjectBoardComposer.NoName`).
- **`rateSource`** es `null` sólo cuando no hay rol. Viaja también sin `projects.billing.manage`: no es una cifra. `hourlyRate` es `null` sin ese
  permiso, aunque se tenga `projects.manage`, o sin rol.

### De dónde sale la tarifa

`ProjectRateCard` (Domain, pura): con los roles de la configuración y las tarifas cotizadas, dice nombre, tarifa y origen de un rol.

| Caso | `roleName` | `hourlyRate` | `rateSource` |
| --- | --- | --- | --- |
| El rol está en `ProjectPricing.Rates` de la cotización | el actual de la configuración | la congelada | `Quoted` |
| No está (o el proyecto es en blanco) | el actual | la de la configuración, al leer | `Settings` |
| Rol archivado o renombrado después | el actual | la misma que le tocaba | el mismo |

- Las tarifas congeladas llegan por el puerto que ya trae la plata de la cotización: `ProjectsBillingPlan` suma
  `IReadOnlyList<ProjectsQuotedRate> RoleRates`, sin valor por defecto, y `ProjectsBillingPlanSource.PlanOf` las mapea de `pricing.Rates`, que ya
  carga. Ninguna consulta nueva. Un proyecto en blanco lleva `[]`.
- La cotización congela **una tarifa por rol para todo el alcance**, fases opcionales incluidas, y no se edita tras la aprobación. Por eso un rol
  que sólo estaba en una fase opcional no aceptada también es `Quoted`: esa fase se puede agregar después.
- Un rol con horas pero sin tarifa congelada cae a `Settings`, igual que `ProjectQuotationComposer.RateFor`.
- La tarifa **no se copia** en la fila del equipo: la cotizada ya está congelada en su fuente y la de la configuración debe seguir a la
  configuración.
- **El tablero sigue sin ver dinero.** Las tarifas salen sólo por `IProjectsBillingPlanSource` hacia `…/team`. No pasan por
  `IProjectsQuotationSource`, `ProjectsQuotationFacts` ni `ProjectBoardDto`; `TheBoardRoutesStillCarryNoMoney` lo fija con una tarifa trampa.
- **Moneda.** La respuesta no la trae: es la `currency` de `GET …/billing`. La tarifa de la configuración no tiene moneda y se usa tal cual, como
  ya hace la cotización. Ver `Risk`.

### Qué se guarda

`ProjectBillingSettings` (Domain, raíz propia fuera de `Project`): los ajustes de cobro del proyecto. Hoy sólo tiene el equipo; la rebanada 9 les
suma sus columnas y usa la misma versión.

- **`projects.project_billing_settings`**: `project_id` (PK `PK_project_billing_settings`, FK a `projects.projects` con `CASCADE`), `tenant_id`,
  `version` (`bigint`, token de concurrencia), `created_at`, `updated_at`.
- **`projects.project_team_members`**: `project_id` y `member_id` (PK `PK_project_team_members`), `tenant_id`, `role_id`; FK de `project_id` a
  `project_billing_settings` con `CASCADE`.
- `role_id` y `member_id` son referencias blandas, sin FK, como `service_type_id` de las historias: el purgador borra los roles primero, también el
  de un pod viejo. Los roles nunca se borran, sólo se archivan.
- `CASCADE` hasta `projects` cubre al purgador de un pod viejo, que no conoce las tablas (precedente: `project_advance_waivers`).

```csharp
public static ProjectBillingSettings Create(Guid tenantId, Guid projectId, DateTimeOffset now); // Version 0
public bool ReplaceTeam(IReadOnlyList<ProjectTeamAssignment> members, DateTimeOffset now);
public sealed record ProjectTeamAssignment(Guid MemberId, Guid RoleId);
```

`ReplaceTeam` deja el equipo igual a la lista (agrega, cambia el rol en la misma fila, quita). Si no cambia nada devuelve `false` y no toca nada; si
cambia, sube `Version` **una** vez y `UpdatedAt`. El primer guardado deja la versión en 1.

**La versión.** Sin fila vale 0, la convención `IfMatchZero` que `GET …/billing` ya anuncia. `GetProjectBillingHandler` pasa a devolver la real.
No toca `Project.Version`: guardar el equipo no choca con quien mueve historias. Se puede con el proyecto pausado, como cobrar.

**Dos a la vez.** Con fila, el token de concurrencia da 412. En el primer guardado las dos insertan con `If-Match: "0"`; la segunda choca con la
llave primaria de los ajustes (`PK_project_billing_settings`) y `ProjectsUnitOfWork` la traduce **por nombre de índice** a 412 `concurrency.conflict`.
Con la llave foránea entre las dos tablas EF inserta primero el padre (comprobado en la prueba de carrera, que afirma el nombre de la restricción); la
constante de la llave primaria del equipo se queda como red de seguridad.

### El `PUT`

Reemplazo completo de la lista, como `PUT /projects/roles`. Orden:

1. Endpoint: `IfMatchPrecondition.RequireVersion(header, IfMatchZero.Accepted, …)`; sin cabecera, 428 `precondition.if_match_required`.
2. `ProjectsAuthorization.EnsureAsync` con `projects.billing.manage`: 403 `authorization.denied` (otra empresa en la ruta también) y 403
   `tenancy.module_not_enabled`.
3. `ReplaceProjectTeamValidator`: 422 `validation.failed` con `errors`.
4. Proyecto por empresa e id: 404 `projects.project.not_found`.
5. `(settings?.Version ?? 0) != ExpectedVersion`: 412 `concurrency.conflict`.
6. Personas: 422 `projects.team.member_not_eligible`, con todas las filas malas en `Members[i].MemberId`.
7. Roles: 422 `projects.team.role_invalid`, con todas las filas malas en `Members[i].RoleId`.
8. `ReplaceTeam`. Sin cambios no hay auditoría, guardado ni versión nueva (precedente: `UpdateTimeEntryHandler`). Con cambios, auditoría y datos en el
   mismo `SaveChanges`: acción `projects.team.replaced`, recurso `project`, campos `["team"]`, sin tarifas ni nombres.
9. 200 con el equipo recompuesto por el mismo `ProjectTeamComposer` del `GET`.

**Reglas del cuerpo.**

- `members` ausente o `null`: 422 en `members`. `[]` es válido y quita todos los roles. Fila `null`: 422 en `members[i]`.
- `memberId` ausente o `Guid.Empty`: 422. Repetido: 422 en la fila repetida. `roleId` `Guid.Empty`: 422.
- `roleId` `null` o ausente vale «sin rol» y no se guarda. Así la pantalla puede devolver todo lo que leyó, incluidos los que aún no tienen rol.
- Persona omitida: pierde el rol. Si registró tiempo, sigue saliendo con `roleId` `null`.
- Tope de 500 personas (`ProjectBillingSettings.MaxTeamMembers`; hallazgo de seguridad de la revisión: sin tope, una lista enorme paga una validación por fila y un mapa `errors` enorme; precedente `ProjectRoleCatalog.MaxRoles`). Más de 500: un solo 422 `validation.failed` en `members`, y no se mira ninguna fila. Los repetidos se buscan en una sola pasada.

**Persona elegible.** Cumple una de tres:

- membresía activa con `projects.work` o `projects.manage` (`IProjectsMemberDirectory.ListEligibleAsync`, la regla de `GET /projects/members`);
- ya está en el equipo guardado;
- tiene tiempo registrado en este proyecto.

Las dos últimas evitan que un equipo quede imposible de guardar cuando alguien se va o pierde el permiso: sus horas todavía hay que valorarlas, y su
rol también se puede cambiar.

**Rol válido.** Existe en la empresa y además no está archivado, o se cotizó en este proyecto, o es el que esa persona ya tenía. Inexistente, de otra
empresa y archivado nuevo sin cotizar dan el mismo código y no se distinguen.

### Piezas

| Pieza | Capa y patrón | Nombre |
| --- | --- | --- |
| Tarifa de un rol | Domain, regla pura | `ProjectRateCard`, `ProjectRateSource` (**Tarifa**) |
| Ajustes y equipo | Domain, agregado con hijas | `ProjectBillingSettings`, `ProjectTeamMember` (**Equipo del proyecto**) |
| Tarifas cotizadas | Application, puerto existente ampliado | `ProjectsBillingPlan.RoleRates`, `ProjectsQuotedRate(Guid RoleId, decimal HourlyRate)` |
| Repositorio de ajustes | Application / Infrastructure | `IProjectBillingSettingsRepository` |
| Quién registró tiempo | Application / Infrastructure | `ITimeEntryRepository.ListMemberIdsByProjectAsync` |
| Leer | Application, consulta | `GetProjectTeamQuery`, `GetProjectTeamHandler` |
| Guardar | Application, comando con validador | `ReplaceProjectTeamCommand`, `ReplaceProjectTeamHandler`, `ReplaceProjectTeamValidator` |
| Armar la respuesta | Application, compositor compartido | `ProjectTeamComposer` |
| Rutas | Api del módulo | `GetTeamAsync`, `ReplaceTeamAsync` en `ProjectsEndpoints` |

### Interpretaciones (para «Code Review»)

- I-1. La respuesta es un objeto con `members` y `version`, no un arreglo suelto (`version` es el agregado).
- I-2. Un rol cotizado sólo en una fase opcional no aceptada usa la tarifa cotizada.
- I-3. `roleName` es el nombre actual de la configuración; sólo la tarifa está congelada (precedente: el alcance cotizado en `ProjectReads`).
- I-4. Quien ya está en el equipo o registró tiempo es elegible aunque ya no esté activo o perdiera el permiso.
- I-5. Un rol archivado se acepta si se cotizó o si esa persona ya lo tenía.
- I-6. `roleId` `null` en el cuerpo se acepta y vale «sin rol».
- I-7. `rateSource` viaja aunque quien consulta no vea tarifas.
- I-8. Con sólo `projects.billing.manage` se puede guardar (y ver la respuesta), pero el `GET` pide `projects.read`, como dice el contrato.

### Alternativas descartadas

- Guardar el rol en `Project` y usar su versión (**el camino corto**): cobrar chocaría con quien mueve historias, contra la regla de la necesidad.
- El equipo como `jsonb` en la fila de ajustes: `ProjectsUserReferenceProbe` tiene que buscar por `member_id`.
- Las tarifas por `IProjectsQuotationSource` o el tablero: rompe «el tablero no ve dinero».
- Leer `quotations` por SQL desde Projects: el puerto tipado ya carga esa cotización.
- Copiar la tarifa en la fila del equipo: duplica la congelada y congelaría la de la configuración, contra CA-2.
- FK a `project_roles`: rompe el borrado de una empresa por el orden del purgador.
- Rechazar a quien ya no es elegible: deja el equipo sin poder guardarse y horas sin valorar.
- Rechazar `roleId` `null`: obliga a la pantalla a filtrar lo que ella misma leyó.
- Una ruta por persona: el contrato fija una lista.

## 3. Código a imitar

| Pieza nueva | Imita |
| --- | --- |
| `ProjectRateCard` | `ProjectAdvance` en `P/Modules.Projects.Domain` (regla pura calculada al leer) |
| `ProjectBillingSettings` | `ScopeTemplate` (raíz con `Version`) en `P/Modules.Projects.Domain` |
| Handlers, orden y auditoría | `P/Modules.Projects.Application/ProjectAdvances.cs` (`WaiveProjectAdvanceHandler`) |
| Validador y reemplazo de lista | `P/Modules.Projects.Application/ProjectRoles.cs` (`ReplaceProjectRolesValidator` y su handler) |
| 422 marcado por campo | `P/Modules.Projects.Application/ProjectWriteRules.cs` |
| 412 por versión | `P/Modules.Projects.Application/ProjectCharges.cs` (anular un cobro) |
| Dinero que sale sólo con permiso | `ProjectBoardComposer.HoldOf` |
| Tablas, llave con nombre y `CASCADE` | `ConfigureAdvanceWaiver` en `ProjectsDbContext.cs` |
| Llave compuesta | `HasKey(value => new { … })` en `AutomationsDbContext.cs` |
| Traducción por índice | `ProjectsUnitOfWork.cs` (`AdvanceWaiverPrimaryKey`) |
| Pruebas de persistencia y carrera | `ProjectAdvancePersistenceTests` |
| Pruebas de API | `ProjectBillingApiTests` y `ProjectChargesApiTests` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: 403 y nunca 404 entre empresas, con doble capa; `Up` que nunca borra; auditoría en la misma transacción; validador aunque el dominio
  valide; errores de base en Infrastructure y por nombre de índice; BFF con el motivo en el DTO; TDD con evidencia literal; tuteo.
- `.claude/rules/projects.md`: el dinero sale sólo por `IProjectsBillingPlanSource` y sólo congelado; los cobros viven fuera del tablero.
- `.claude/rules/build-y-despliegue.md`: migraciones expand/contract y rollout con pods viejos.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica va en unitarias; el host, sólo para base y HTTP.
- `.claude/rules/sql-entre-modulos.md`: no aplica SQL crudo nuevo; `ProjectsBillingPlanSource` sigue tipado.
- `docs/atajos.md` y `docs/evidencia.md` del plugin `qcode-dev-ai`.

No hay permiso ni política nuevos: `projects.read` y `projects.billing.manage` ya existen y están registrados.

## 5. Archivos

**Crear**

| Archivo | Responsabilidad |
| --- | --- |
| `P/Modules.Projects.Domain/ProjectRateCard.cs` | Regla de la tarifa y `ProjectRateSource` |
| `P/Modules.Projects.Domain/ProjectBillingSettings.cs` | Raíz, `ProjectTeamMember` y `ProjectTeamAssignment` |
| `P/Modules.Projects.Application/ProjectTeam.cs` | Consulta, comando, validador, handlers y `ProjectTeamComposer` |
| `P/Modules.Projects.Application/ProjectTeamDtos.cs` | DTO de respuesta y de cuerpo, con el motivo de `version` y de cada `null` |
| `P/Modules.Projects.Infrastructure/Persistence/ProjectBillingSettingsRepository.cs` | Repositorio, junto a los demás del módulo |
| `P/Modules.Projects.Infrastructure/Persistence/Migrations/*_AddProjectBillingSettings.cs` | Las dos tablas (generada, con su `Designer`) |
| `T/Modules.Projects.UnitTests/ProjectRateCardTests.cs` | Regla de la tarifa |
| `T/Modules.Projects.UnitTests/ProjectBillingSettingsTests.cs` | `ReplaceTeam` |
| `T/Modules.Projects.UnitTests/ProjectTeamHandlerTests.cs` | `GET` y `PUT` con dobles |
| `T/Modules.Projects.UnitTests/ProjectTeamValidatorTests.cs` | Validador |
| `T/Modules.Projects.IntegrationTests/ProjectTeamPersistenceTests.cs` | Tablas, carreras y tarifas cotizadas |
| `T/Modules.Projects.IntegrationTests/ProjectTeamApiTests.cs` | Rutas y evidencias |

**Modificar**

| Archivo | Cambio |
| --- | --- |
| `P/Modules.Projects.Domain/ProjectsErrorCodes.cs` | `TeamRoleInvalid`, `TeamMemberNotEligible` |
| `P/Modules.Projects.Application/ProjectsPorts.cs` | `RoleRates`, `ProjectsQuotedRate`, `IProjectBillingSettingsRepository`, `ListMemberIdsByProjectAsync` |
| `P/Modules.Projects.Application/ProjectsAuditActions.cs` | `projects.team.replaced` |
| `P/Modules.Projects.Application/ProjectBillingPlanReader.cs` | `[]` en el proyecto en blanco |
| `P/Modules.Projects.Application/ProjectBilling.cs`, `ProjectBillingDtos.cs` | Versión real; `Version` pasa de `int` a `long`; corregir el comentario «todavía no tienen fila» |
| `P/Modules.Projects.Infrastructure`: `ProjectsDbContext.cs`, `ProjectsUnitOfWork.cs`, repositorio de tiempos, `ProjectsInfrastructureExtensions.cs` | Tablas, 412 por índice, consulta de personas y registro |
| `P/Modules.Projects.Infrastructure`: `ProjectsTenantDataPurger.cs`, `ProjectsUserReferenceProbe.cs` | Borrar las dos tablas antes de `projects`; décima columna de persona |
| `ProjectsDbContextModelSnapshot.cs` | Lo regenera la migración |
| `P/Modules.Projects.Api/ProjectsEndpoints.cs` | Las dos rutas y el mensaje de su 428 |
| `src/Bootstrapper/ProjectsBillingPlanSource.cs` | Mapear `pricing.Rates` |
| `src/Bootstrapper/Registration/ProjectsRegistration.cs` | Registrar handlers, validador y compositor, uno por uno |
| `T/…/ProjectsTestDoubles.cs`, `ProjectAdvanceHandlerTests.cs`, `ProjectBillingHandlerTests.cs`, `ProjectChargeInvoicePaymentHandlerTests.cs`, `ProjectChargesHandlerTests.cs` | `RoleRates` en cada `new ProjectsBillingPlan(…)`; doble del repositorio de ajustes; prueba de la versión real |
| `T/…/ProjectsQuotationSeed.cs` | Parámetro opcional `rates` en `ApproveWithBillingAsync` y `SetUpApprovedWithBillingAsync` (hoy `Rates: []`) |
| `T/…/ProjectBillingApiTests.cs` | Tarifa trampa en `TheBoardRoutesStillCarryNoMoney` |
| `T/…/ProjectsMigrationTests.cs`, `ProjectsTenantDataPurgerTests.cs`, `ProjectsUserReferenceProbeTests.cs` | Casos de las tablas nuevas |
| `tests/ArchitectureTests/ArchitectureTests/ValidationErrorKeys.snapshot.txt` | Las claves de `ReplaceProjectTeamValidator`, a mano |
| `README.md` | Subsección «Equipo con rol y tarifa (tarjeta 645)» después de las del cobro; corregir «`version` (hoy 0…)» |
| `.claude/rules/projects.md` | Tarifas cotizadas por el plan, ajustes de cobro con versión propia, referencias blandas |
| `docs/glosario.md` | Entrada **Equipo del proyecto** y **Tarifa** corregida, en orden alfabético |

`docs/estado.md` no se toca en la rama. Si un archivo de prueba está en otro proyecto de `T` que el que dice la tabla, manda dónde está hoy.

## 6. Pasos

Cada paso es RED, GREEN y commit. Un RED de compilación se evidencia con la salida del build, sin contenedores.

### Bloque 1 — La tarifa y lo que se guarda

1. **La regla de la tarifa.** (CA-1, CA-2)
   - Pruebas, `ProjectRateCardTests`:
     - `AQuotedRoleKeepsTheFrozenRate`: cotizada 95 000 y configuración 120 000 da 95 000 y `Quoted`.
     - `ARoleThatWasNotQuotedUsesTheSettingsRate`: 120 000 y `Settings`.
     - `WithoutQuotedRatesEveryRoleUsesTheSettings`: lista cotizada vacía (en blanco).
     - `AnArchivedOrRenamedRoleKeepsItsRateAndShowsItsCurrentName`: archivado y renombrado, con y sin tarifa cotizada.
     - `AnUnknownRoleHasNoRate`: `Find` devuelve `null`.
   - Cambio: `ProjectRateCard(IReadOnlyList<ProjectRole> roles, IReadOnlyDictionary<Guid, decimal> quotedRates)`, con
     `ProjectRoleRateView? Find(Guid roleId)` (`Name`, `HourlyRate`, `Source`) y `bool IsQuoted(Guid roleId)`.
2. **El reemplazo del equipo.**
   - Pruebas, `ProjectBillingSettingsTests`:
     - `NewSettingsStartAtVersionZeroWithoutTeam`.
     - `TheFirstTeamRaisesTheVersionToOne`.
     - `ReplacingAddsChangesAndRemovesInOneVersion`: de {A:x, B:x} a {A:y, C:x} deja A:y y C:x, y sube uno.
     - `TheSameTeamInAnotherOrderChangesNothing`: devuelve `false`, misma `Version` y mismo `UpdatedAt`.
     - `AnEmptyListClearsTheTeam`.
   - Cambio: `ProjectBillingSettings`, `ProjectTeamMember` y `ProjectTeamAssignment` con las firmas de Diseño.
3. **Las tarifas congeladas llegan por el plan.** (CA-1)
   - Pruebas, `ProjectTeamPersistenceTests`:
     - `ThePlanCarriesTheRatesFrozenInTheQuotation`: seed con `DevelopmentRole` a 95 000; `IProjectsBillingPlanSource.FindAsync` trae ese par, y sigue
       igual después de subir la configuración a 150 000.
   - Cambio: `RoleRates` sin valor por defecto en `ProjectsBillingPlan`, `PlanOf`, el lector y las diez construcciones; el parámetro `rates` del seed.
4. **Las tablas.**
   - Pruebas:
     - `ProjectsMigrationTests.AddProjectBillingSettingsOnlyCreatesItsTables`: el `Up` son dos `CreateTable` (con sus índices, si salen) y ningún SQL.
     - `ProjectTeamPersistenceTests.SettingsRoundTripWithTheirTeam`: guarda, relee con el equipo y cambia un rol; el repositorio no la encuentra con otra
       empresa.
     - `ProjectTeamPersistenceTests.TwoFirstSavesAtOnceLeaveOneAndTheOtherIs412`: dos `DbContext` insertan la misma llave; el segundo lanza
       `RequestConcurrencyException` `concurrency.conflict`.
     - `ProjectTeamPersistenceTests.TwoChangesOfTheSameVersionLeaveOne`: igual, con la fila ya creada y sólo el equipo cambiado.
     - `ProjectTeamPersistenceTests.MembersWithTimeComeOnceAndOnlyFromTheirProject`: dos registros de Walter y uno en otro proyecto dan un solo id.
     - `ProjectsTenantDataPurgerTests` y `ProjectsUserReferenceProbeTests`: las dos tablas en la lista literal y sembradas; una persona que sólo está en un
       equipo retiene al usuario.
   - Cambio: configuración en `ProjectsDbContext`, repositorios, las dos constantes en `ProjectsUnitOfWork`, purgador, sonda, registro y migración:
     `dotnet ef migrations add AddProjectBillingSettings --project src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext -o Persistence/Migrations`.
     Lee el `Up` generado: sólo crea.

### Bloque 2 — Los casos de uso

5. **Leer el equipo.** (CA-1 a CA-4)
   - Pruebas, `ProjectTeamHandlerTests`:
     - `ReadingShowsRoleRateAndSource`: un rol cotizado y otro no, con `projects.read` y `projects.billing.manage`.
     - `ABlankProjectUsesTheSettingsRates`.
     - `WhoLoggedTimeAppearsWithoutRole`: `RoleId`, `RoleName`, `HourlyRate` y `RateSource` en `null`.
     - `WhoHasRoleAndTimeAppearsOnce`.
     - `WithoutBillingPermissionNoRateTravels`: con `projects.read` y `projects.manage`, todas las `HourlyRate` en `null` y `RateSource` presente.
     - `TheListIsOrderedByNameAndThenId`, con un nombre faltante como «Sin nombre».
     - `WithoutSettingsTheVersionIsZero`.
     - `ReadingWithoutPermissionIsDenied` y `AnUnknownProjectIsNotFound`.
   - Cambio: DTO, `ProjectTeamComposer`, consulta y handler:

     ```csharp
     public sealed record ProjectTeamDto(IReadOnlyList<ProjectTeamMemberDto> Members, long Version);
     public sealed record ProjectTeamMemberDto(
         Guid MemberId, string Name, Guid? RoleId, string? RoleName, decimal? HourlyRate, string? RateSource);
     public sealed record ReplaceProjectTeamRequest(IReadOnlyList<ProjectTeamMemberRequest?>? Members);
     public sealed record ProjectTeamMemberRequest(Guid? MemberId, Guid? RoleId);
     ```
6. **El validador.**
   - Pruebas, `ProjectTeamValidatorTests`: `MissingMembersIsMarked`, `AnEmptyListIsValid`, `ANullRowIsMarked`, `AMissingOrEmptyMemberIdIsMarked`,
     `ARepeatedMemberIsMarkedOnTheRepeatedRow` (la clave es `Members[1].MemberId`, no la primera), `AnEmptyRoleIdIsMarked` y `ANullRoleIsValid`.
     `ValidationErrorKeyTests` queda en rojo hasta agregar a mano las líneas del snapshot, después de las de `ReplaceProjectRolesValidator`.
   - Cambio: `ReplaceProjectTeamValidator`.
7. **Guardar el equipo.**
   - Pruebas, `ProjectTeamHandlerTests`:
     - `SavingReplacesTheTeamAuditsAndReturnsIt`: versión 1, una auditoría `projects.team.replaced` con `["team"]` y un solo guardado.
     - `SavingTheSameTeamWritesNothing`: sin auditoría ni guardado, misma versión. También `[]` sin fila previa.
     - `AStaleVersionIsConflict`: teoría con fila en 1 y `0` esperado, y sin fila y `1` esperado.
     - `AMemberWhoCannotBeOnTheTeamIsMarked`: Ada (sin permiso) y un id inventado marcan sus dos filas; nada se guarda.
     - `WhoIsAlreadyOnTheTeamOrLoggedTimeCanStillBeSaved`: teoría con Sara (suspendida), en el equipo o con tiempo, y con cambio de rol.
     - `AnInvalidRoleIsMarked`: teoría inexistente y archivado sin cotizar.
     - `AnArchivedRoleIsAcceptedIfQuotedOrAlreadyHeld`; el mismo rol archivado para **otra** persona, sin cotizar, da `role_invalid`.
     - `ANullRoleRemovesTheMemberFromTheTeam`: sale de la lista sin tiempo; con tiempo, sigue sin rol.
     - `APausedProjectAcceptsItsTeam` y `SavingDoesNotTouchTheProjectVersion`.
     - `SavingNeedsBillingManage`: con `projects.manage` solo, 403.
   - Cambio: comando y handler en el orden de Diseño, códigos de error y acción de auditoría.
8. **El plan de cobro muestra la versión real.**
   - Pruebas, `ProjectBillingHandlerTests`: `TheVersionIsTheOneOfTheBillingSettings` (fila en 3 da 3); la que hoy afirma 0 queda como el caso sin fila.
   - Cambio: `GetProjectBillingHandler` recibe el repositorio de ajustes; `Version` `long` y comentarios corregidos.

### Bloque 3 — Rutas, evidencia y documentos

9. **Las rutas, de punta a punta.** (CA-1 a CA-4) Pruebas, `ProjectTeamApiTests`:

   | Prueba | Qué afirma | Evidencia |
   | --- | --- | --- |
   | `AQuotedRoleKeepsItsRateAfterTheSettingsChange` | Congelada a 95 000; `PUT /projects/roles` la sube y el `GET` sigue en 95 000 `Quoted` | `projects_team_quoted_rate.json` |
   | `ABlankProjectFollowsTheSettingsRate` | 120 000 `Settings`; al cambiar la configuración, cambia | `projects_team_blank_settings_rate.json` |
   | `WhoLoggedTimeAppearsWithoutRole` | Walter con los cuatro campos presentes y en `null` | `projects_team_member_without_role.json` |
   | `WithoutBillingPermissionNoRateTravels` | Con `projects.read` y `projects.manage`, `hourlyRate` `null` y el cuerpo sin `95000` | `projects_team_without_billing_permission.json` |
   | `SavingTheTeamRaisesTheBillingVersionOnly` | 200, `version` 1, igual en `GET …/billing`; el tablero conserva la suya; una auditoría | `projects_team_saved.json` |
   | `AnotherTenantsRoleIsInvalid` | 422, `errors["members[0].roleId"]`, nada guardado | `projects_team_role_invalid.json` |
   | `SomeoneWhoCannotWorkIsNotEligible` | 422, `errors["members[0].memberId"]` | `projects_team_member_not_eligible.json` |
   | `AStaleVersionIs412` | Segundo `PUT` con `If-Match: "0"` | `projects_team_version_conflict.json` |
   | `WithoutIfMatchIs428` | `precondition.if_match_required` | `projects_team_if_match_required.json` |
   | `AnotherTenantIsForbidden` | Empresa ajena en la ruta, 403 en `GET` y `PUT`; un proyecto ajeno en la propia, 404 | `projects_team_other_tenant_forbidden.json` |
   | `TwoFirstSavesAtOnceLeaveOne` | Un 200 y un 412, sin 500 (`AssertRaceStatusesAsync`) | sin evidencia propia |

   - Además, `ProjectBillingApiTests.TheBoardRoutesStillCarryNoMoney` siembra una tarifa trampa y comprueba que ninguna ruta del tablero la trae.
   - Cambio: las dos rutas en `ProjectsEndpoints` y los registros en `ProjectsRegistration`. El RED es el 404 de la ruta.
   - Cada evidencia la deja la prueba con `ProjectsApiHarness.SendAsync(..., evidenceFile: "…")` en `TestResults/evidencia`.
10. **Los documentos.** `README.md`, `.claude/rules/projects.md` y `docs/glosario.md`. Sin prueba: es texto.

Al cerrar cada bloque se corren completos los proyectos unitario de Projects y `ArchitectureTests`, y las clases de integración tocadas. En el bloque 1,
también `TenantDeletionCoverageTests` (`tests/Modules/Tenancy/Modules.Tenancy.IntegrationTests`). El gate lo corre la sesión que cierra la rama.

## 7. Atajos prohibidos

No hay ninguno aprobado. Los que tientan:

- Poner la versión o el rol en `Project`, o devolver una versión que no sale de la fila.
- Dar `RoleRates` un valor por defecto para no tocar las diez construcciones: escondería un plan sin tarifas.
- Pasar tarifas por el tablero o por `IProjectsQuotationSource`, o leer `quotations` por SQL.
- Copiar la tarifa en `project_team_members`.
- Ocultar la tarifa en el endpoint en vez de en el compositor, u ocultarla con `CanSeeRates` (es `projects.manage`).
- Decidir elegibilidad o rol en el validador o en el endpoint.
- Traducir el choque del primer guardado a 412 por `SqlState` sin mirar el índice, o capturarlo en Application.
- Armar la respuesta dos veces, una en el `GET` y otra en el `PUT`.
- Una consulta por persona para nombres, roles o tiempos.
- Saltarse el purgador o la sonda, o sacar la tabla de `TenantDeletionCoverageTests`.
- Regenerar el snapshot sin leer qué líneas cambian, o editar una prueba que se rompe quitándole la afirmación.
- Evidencia tomada a mano: sale sólo de las pruebas nombradas.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- Nombres de ayudantes y variables, y si una teoría es `[Theory]` o un recorrido.
- El tipo que devuelve `ProjectRateCard.Find` y si el compositor es estático o inyectado, como lo hagan sus vecinos.
- La redacción de los mensajes de error y del 428, tuteando.
- Los índices secundarios que genere EF, si no agregan una operación que no sea crear.
- El lugar exacto de los archivos dentro de cada proyecto, junto a sus vecinos.
- La redacción del README y de la regla, sin repetir este spec.

Una desviación del contrato, del orden de errores o de las tablas no queda a criterio: se avisa y se registra.

Risk: medio. Migración aditiva de dos tablas y cambio en un puerto que usan el plan, los cobros y el anticipo. Durante el despliegue un pod viejo
responde `version: 0` en `GET …/billing`; el peor caso es un 412 que pide recargar. Queda abierto para las rebanadas 8 y 9: la tarifa de la
configuración no tiene moneda, así que en un proyecto cotizado en dólares un rol no cotizado tomaría una cifra pensada en la moneda de la empresa.
