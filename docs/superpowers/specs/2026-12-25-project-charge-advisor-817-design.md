# 817 - Proyectos: congelar en el cobro facturado a quién se le cuenta la venta

- Tarjeta: <https://trello.com/c/HjQzNxDI>.
- Rama: `feat/project-charge-advisor-817`, desde `develop` `92aaa8d82`, que ya trae la 800.
- Va a `main` junto con la 800 (<https://trello.com/c/u5u1lpRf>) o antes, nunca después.

En las rutas, `P` es `src/Modules/Projects/Modules.Projects` y `T` es `tests/Modules/Projects/Modules.Projects` (`P.Domain/X.cs` es
`src/Modules/Projects/Modules.Projects.Domain/X.cs`). `R` es `tests/Modules/Reporting/Modules.Reporting.IntegrationTests`.

## 1. Qué y por qué

Pedido, literal de la tarjeta:

> Proyectos: congelar en el cobro facturado a quién se le cuenta la venta
>
> Qué y por qué: desde la 800 el responsable de un proyecto se puede cambiar. El informe de ventas cuenta cada cobro al responsable de hoy, así que
> al cambiarlo todas las ventas ya facturadas pasan al nuevo: cambian el ranking, el filtro por asesor y quién las ve. El owner decidió el
> 2026-12-25 (`APROBADO` en https://trello.com/c/u5u1lpRf) congelar el responsable en el cobro al facturar. Necesidad:
> https://trello.com/c/QsZy88pJ. Va antes de llevar la 800 a `main`: el responsable anterior no queda guardado.
>
> Verificado en el código:
>
> - src/Bootstrapper/OrdersReportSource.cs: `ProjectChargesBranch` toma `p.responsible_member_id AS advisor_id` de `projects.projects`, y el filtro de
>   asesor usa la misma columna. Ese filtro también es el alcance de quien no tiene `reporting.all_advisors.read`.
> - `ProjectCharge` queda facturado por dos caminos: `SetInvoice` (a mano, también corrige una factura existente) y `MarkInvoicedElectronically`.
>   `RemoveInvoice` y `ReleaseElectronicInvoice` quitan la factura.
> - Hoy el cobro no guarda ningún responsable.
>
> Requisitos:
>
> - El cobro guarda al responsable del proyecto al quedar facturado, por los dos caminos. Si se le quita la factura, se suelta; al facturar otra vez,
>   toma al responsable de ese momento.
> - El informe (lista, resumen, ranking y filtro) usa el guardado.
> - Migración aditiva: una columna nula en `projects.project_charges`. Los cobros ya facturados o pagados se completan con el responsable que tenga
>   el proyecto al migrar. No borra ni pisa datos.
> - Sin rutas, permisos ni campos nuevos en las respuestas.
> - Corregir lo que hoy dice «el responsable de hoy»: README, .claude/rules/projects.md y la decisión D-3 de
>   2026-12-22-project-sales-report-666-design.md. Revisar también .claude/rules/sql-entre-modulos.md, porque el informe lee estas columnas por
>   nombre.
>
> Términos: ninguno. Escenarios: ninguno. Prototipo: ninguno. Habilita: ninguna. Decisiones pendientes: ninguna.

Prototipo: ninguno
Necesidad: https://trello.com/c/QsZy88pJ
Evidencia: ninguna

Criterios de aceptación (literales; el número es para citarlos):

- (CA-1) Cambiar el responsable de un proyecto no mueve ninguna venta ya facturada; las que se facturen después van al nuevo.
- (CA-2) Quien no ve a todos los asesores sigue viendo lo que se facturó siendo responsable, y ponerse de responsable no le muestra lo facturado antes.
- (CA-3) Pagar un cobro no cambia a quién se le cuenta.
- (CA-4) Corregir el número o la fecha de una factura tampoco lo cambia.
- (CA-5) Un cobro facturado antes de la migración sigue saliendo en el informe.

Atajos aprobados por el owner: ninguno.

## 2. Diseño

Términos: ninguno nuevo. **Cobro** (`ProjectCharge`) y **Responsable del proyecto** (`ResponsibleMemberId`) ya están en `docs/glosario.md`. El campo
nuevo es el responsable del proyecto cuando el cobro quedó facturado: `ProjectCharge.InvoicedResponsibleMemberId`, columna
`invoiced_responsible_member_id`.

### 2.1 Lo verificado en el código

- Un cobro pasa a `Invoiced` sólo por `SetInvoice` y `MarkInvoicedElectronically`, y vuelve a `Confirmed` sólo por `RemoveInvoice` y
  `ReleaseElectronicInvoice`. Pagar y quitar el pago mueven entre `Invoiced` y `Paid` y no tocan la factura. Anular exige quitar antes la factura.
- `SetInvoice` también corrige una factura a mano que ya existe: ahí el cobro ya está `Invoiced`.
- **`projects.FindAsync` rastrea el proyecto, y una segunda lectura en la misma petición devuelve la instancia vieja.** En la factura electrónica,
  `IssueProjectChargeInvoiceHandler` llama a `EnsureAccessAsync` (que ya carga el proyecto) antes de ir al proveedor y marca el cobro después, con el
  mismo `DbContext`. Tomar `project.ResponsibleMemberId` al marcar congelaría al de antes de la llamada. En la factura a mano, el handler carga el
  proyecto antes de esperar el candado del cobro: el mismo problema, más corto.
- La edición del proyecto (800) sube `projects.version`; facturar sube sólo `project_charges.version`. Ninguno mira la versión del otro.

### 2.2 Quién lee al responsable

| Lector | Qué hace con esta tarjeta |
| --- | --- |
| `OrdersReportSource.ProjectChargesBranch` | Única rama que saca ventas de proyectos. De su `advisor_id` salen la columna de la lista y su nombre, el ranking, el conteo de «Otros» y el resumen, también el del período anterior. **Cambia** |
| `OrdersReportSource.ReportRowsSql`, filtro de asesor | El filtro `advisorId` y el alcance de quien no tiene `reporting.all_advisors.read` (`ScopeAdvisorAsync`). **Cambia** |
| Margen, cotizaciones, clientes y cambios de precio | No leen proyectos; margen rechaza `source=Project`. No cambian |
| Rentabilidad del proyecto | No agrupa ventas por responsable. No cambia |
| `ProjectChargeInvoicing` → `InvoicingProjectCharges`, `SiigoProjectChargeInput` | El vendedor de una factura que se está emitiendo: el de ese momento. No es el informe; no cambia |
| Tablero, lista de proyectos, avisos de horas | El responsable vigente. No cambian |

El backend no tiene otra exportación del informe de ventas: `IOrdersReportSource` sólo lo consumen `ListOrdersReportHandler` y el del
resumen. Las herramientas del copiloto (`CopilotReportTools`) pasan por esas mismas consultas: cambian con el informe, sin tocarlas.

### 2.3 Piezas

**Domain (`P.Domain/ProjectCharge.cs`)**

- `public Guid? InvoicedResponsibleMemberId { get; private set; }`. `null` sin factura, y en uno facturado por un pod viejo (§2.6).
- `public bool SetInvoice(string number, DateOnly issuedOn, Guid responsibleMemberId, ProjectInvoiceGate gate, DateTimeOffset now)`: lo asigna **sólo si
  el cobro estaba `Confirmed`**. Al corregir no lo toca, tampoco si está en `null` (CA-4).
- `public bool MarkInvoicedElectronically(string number, DateOnly issuedOn, Guid responsibleMemberId, DateTimeOffset now)`: lo asigna al marcar. Repetir
  la misma factura devuelve `false` y no lo toca.
- `RemoveInvoice` y `ReleaseElectronicInvoice` lo dejan en `null`, junto a los demás campos de la factura.
- `SetPayment` y `RemovePayment` no lo miran (CA-3).
- `Guid.Empty` es `ArgumentException` en los dos métodos, antes de tocar nada: es un error de programación, no un 422.

**Application (`P.Application`)**

- `IProjectRepository.FindResponsibleAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) : Task<Guid?>`: sin seguimiento, sólo la
  columna. `null` si el proyecto no existe en el tenant. El `<summary>` dice por qué no sirve `FindAsync` (§2.1).
- `ProjectChargeWriter` recibe `IProjectRepository`. `SetInvoiceAsync` lee al responsable **ya con el candado del cobro**, dentro del `apply`, y se lo pasa al
  agregado.
- `ProjectChargeElectronicInvoicing.ChangeAsync` y `ChangeAndSaveAsync` pasan a recibir `Func<ProjectCharge, DateTimeOffset, Task<bool>>`. Marcar lee al
  responsable dentro de esa función: después de la llamada al proveedor y otra vez en el reintento. Soltar envuelve su resultado con `Task.FromResult`.
- Si la lectura da `null`, `ProjectsNotFound.Project(id)`: el 404 que ya existe.
- `InvoiceSetFields` e `InvoiceRemovedFields` ganan `invoicedResponsibleMemberId`, para que la auditoría nombre lo que la escritura cambia. Va el nombre del campo,
  nunca el id. Igual que hoy, una corrección lleva la lista completa. (La 818 reemplazó esta última frase: una corrección nombra sólo lo que cambió,
  ver [`2026-12-25-charge-invoice-audit-fields-818-design.md`](2026-12-25-charge-invoice-audit-fields-818-design.md).)
- Ni `ProjectChargeDto` ni ningún otro contrato cambia. Tampoco los puertos de Facturación: el responsable lo averigua Proyectos.

**Infrastructure (`P.Infrastructure/Persistence`)**: la columna en `ProjectsDbContext` (`uuid` nula, referencia blanda sin FK ni índice, como
`created_by_member_id`), `FindResponsibleAsync` en `ProjectRepository`, la sonda (§2.7) y la migración (§2.5).

**Bootstrapper**: `OrdersReportSource` (§2.4). El registro de dependencias no cambia: `IProjectRepository` ya está registrado.

### 2.4 El informe

Una constante, usada en el `SELECT` de `ProjectChargesBranch` y en el filtro de asesor, para que la lista y el alcance nunca digan cosas distintas:

```csharp
private const string ChargeAdvisor = "COALESCE(c.invoiced_responsible_member_id, p.responsible_member_id)";
```

- `advisor_id` de la rama es `ChargeAdvisor`, y el filtro queda ` AND COALESCE(...) = @advisor_id`, armado con la misma constante.
- La unión con `projects.projects` se queda: de ahí sale el cliente y el respaldo.
- `ReportRow.AdvisorId` sigue sin admitir nulo: el respaldo nunca lo es.
- No hace falta un índice: la rama ya filtra por empresa y estado, y hoy tampoco hay índice por responsable.

### 2.5 La migración

`AddProjectChargeInvoicedResponsible`, **aditiva**. El `Up` tiene dos operaciones: `AddColumn<Guid>` nula, sin valor por defecto, y este relleno:

```sql
UPDATE projects.project_charges AS c
SET invoiced_responsible_member_id = p.responsible_member_id
FROM projects.projects AS p
WHERE p.id = c.project_id
  AND p.tenant_id = c.tenant_id
  AND c.status IN ('Invoiced', 'Paid')
  AND c.invoiced_responsible_member_id IS NULL;
```

- **No borra, no convierte ni pisa nada:** escribe sólo la columna recién creada y sólo donde está en `NULL`. No sube `version` ni `updated_at`: una pantalla
  abierta no pierde su `If-Match` por el despliegue.
- Un cobro `Draft`, `Confirmed` o `Voided` queda en `NULL`.
- El `Down` quita la columna. Sólo corre en un rollback manual.
- Con las reglas del repo, el resultado de revisar este `Up` se le informa al owner antes del merge, aunque no borre.

### 2.6 La ventana del despliegue

Entre la migración y la salida del último pod viejo, un pod viejo puede facturar un cobro sin nombrar la columna. Queda `Invoiced` con `NULL`.

- **No desaparece ni tumba el informe:** `COALESCE` lo cuenta al responsable vigente, que es lo que hacía hasta hoy. Un `INNER` sobre la columna o un filtro
  sin respaldo lo escondería en silencio.
- **Limitación:** mientras siga en `NULL`, esa venta sí se mueve si cambian al responsable. No se congela sola al pagarla ni al corregirla.
- **Se cierra en una release posterior,** cuando ya no quede ningún pod viejo, con otra migración que repite el mismo `UPDATE` de §2.5. Es el segundo paso de
  expand/contract, no va en esta rama. Quien cierre la rama lo anota en «Migraciones de contrato pendientes» de `docs/estado.md`, en `develop`. Para saber
  si hace falta, después del despliegue:

  ```sql
  SELECT count(*) FROM projects.project_charges
  WHERE status IN ('Invoiced', 'Paid') AND invoiced_responsible_member_id IS NULL;
  ```

- **Un pod viejo que quita la factura** deja la columna llena en un cobro `Confirmed`. No sale en el informe, y un pod nuevo que lo facture la reemplaza, porque
  asigna siempre que viene de `Confirmed`. Sólo si el pod viejo la quita y la vuelve a poner, con el responsable cambiado en medio, queda el anterior. Se
  acepta: exige las tres cosas en los minutos del despliegue.
- No se agrega un `CHECK` de «facturado implica responsable»: el pod viejo fallaría al facturar.

### 2.7 La sonda de usuarios

La columna **entra** en `ProjectsUserReferenceProbe`. Después de cambiar al responsable, el cobro puede ser lo único que nombra al anterior; sin la sonda,
Identity podría borrar a ese usuario y el ranking mostraría su venta sin nombre. Es la duodécima columna de la lista del `<summary>` en esta base.

Los demás sitios que enumeran columnas de `project_charges` no cambian: `CompanyUsageChecker` mira la empresa, `ProjectsTenantDataPurger` borra filas
completas y `CustomerMergeReferences` mueve clientes. Ningún otro módulo lee la columna de miembro de un cobro.

### 2.8 Facturar y cambiar al responsable a la vez

No se agrega un candado. Se lee al responsable confirmado en la base justo antes de escribir el cobro:

- Un cambio confirmado **antes** de esa lectura se ve, también si pasó durante la llamada al proveedor o la espera del candado.
- Un cambio que se confirma **entre** la lectura y el guardado equivale a haber facturado un instante antes: la edición del proyecto no lee los cobros, así
  que ese orden es válido y el resultado es el mismo.
- Dos escrituras del mismo cobro las sigue separando `project_charges.version`.

Si la marca electrónica falla y se reintenta después («Emitir» repite sólo la marca, y «Resolver» también marca), se congela al responsable del momento en que
el cobro queda facturado, que es lo que pide la tarjeta.

### 2.9 Decisiones tomadas

Decisión tomada: un cobro facturado con la columna nula se cuenta al responsable vigente con `COALESCE`; alternativa: dejarlo sin asesor, que lo saca del filtro y del ranking; se deshace con: quitar el respaldo de la constante `ChargeAdvisor`.

Decisión tomada: las filas que un pod viejo deje en nulo se completan en una migración de una release posterior; alternativa: desplegar con corte (`Recreate`) para que no exista la ventana; se deshace con: no escribir esa segunda migración.

Decisión tomada: corregir la factura de un cobro con la columna nula la deja nula; alternativa: completarla al corregir, que repararía sólo algunas filas y con una regla más en el agregado; se deshace con: asignarla en `SetInvoice` también cuando está nula.

Decisión tomada: el responsable se lee sin seguimiento justo antes de escribir, sin candado nuevo; alternativa: un candado de la fila del proyecto (`FOR SHARE`), que haría esperar a quien mueve historias; se deshace con: tomar el candado antes de `FindResponsibleAsync`.

Decisión tomada: la columna entra en `ProjectsUserReferenceProbe`; alternativa: dejarla por fuera y mostrar la venta sin nombre si se borra al usuario; se deshace con: quitar la condición de la sonda.

Decisión tomada: la auditoría de poner y quitar la factura nombra también `invoicedResponsibleMemberId`; alternativa: no nombrarlo por ser un dato derivado; se deshace con: quitarlo de las dos listas de campos.

Decisión tomada: el campo se llama `InvoicedResponsibleMemberId` y la columna `invoiced_responsible_member_id`; alternativa: `AdvisorId`, el nombre del informe, que en Proyectos no existe; se deshace con: renombrarla antes de llevarla a `main`; después, exige expand/contract.

### 2.10 Descartadas

- **El camino corto:** pasarle al agregado `project.ResponsibleMemberId` del proyecto ya cargado. No agrega un método ni una dependencia, pero congela al anterior
  si lo cambian mientras responde el proveedor (§2.1).
- Reconstruirlo en el informe con la auditoría de `projects.project.updated`: sólo lleva nombres de campos, no quién era.
- Una tabla con la historia de responsables del proyecto: obliga al informe a cruzar fechas y la tarjeta pide una columna.
- Copiar al responsable en los cobros desde `UpdateProjectHandler`: mete el dinero en la edición del tablero y sube la versión de cobros que nadie tocó.
- Congelar al marcar o al confirmar el cobro: la venta nace con la factura.
- Que Facturación mande al responsable en `MarkInvoicedAsync`: el dato es de Proyectos y esa foto se tomó antes de la llamada.
- Parámetro opcional en `SetInvoice`: un llamador nuevo que lo olvide deja la columna nula sin que nada falle.

## 3. Código a imitar

| Pieza | Archivo que ya lo hace |
| --- | --- |
| Campo que se congela y se suelta con la factura | `P.Domain/ProjectCharge.cs`, `InvoiceSource` |
| Columna nula de un id de membresía, sin FK | `P.Infrastructure/Persistence/ProjectsDbContext.cs`, `created_by_member_id` |
| Migración: columna y relleno sólo de la columna nueva | `P.Infrastructure/Persistence/Migrations/20261219141406_AddStoryNumberCounter.cs`; con `IS NULL`, `20261223041800_AddRoleRateCurrency.cs` |
| `FindResponsibleAsync`: una columna, sin seguimiento, del dato vigente | `P.Infrastructure/Persistence/ProjectsRepositories.cs`, `FindIdForQuotationAsync` y `FindHoursFactsAsync` |
| Leer ya con el candado del cobro | `P.Application/ProjectCharges.cs`, `SetPaymentAsync` |
| Forma del `Up`, sin base | `T.IntegrationTests/ProjectsMigrationTests.cs`, `TheStoryNumberCounterUpOnlyAddsTheColumnAndFillsIt` |
| Relleno contra Postgres | `T.IntegrationTests/ProjectStoryNumberMigrationTests.cs` y `ProjectRoleRatesMigrationTests.cs` |
| Lectura que no se queda con lo rastreado | `T.IntegrationTests/ProjectChargePersistenceTests.cs`, `TheInvoicingSnapshotDoesNotLeaveTheChargeInTheContext` |
| Sonda | `T.IntegrationTests/ProjectsUserReferenceProbeTests.cs`, `WhoMarkedAChargeIsRetained` |
| Algo que cambia mientras se espera el candado | `T.UnitTests/ProjectChargeInvoicePaymentHandlerTests.cs`, `ThePaymentAsksForTheAnnulledInvoiceAfterTheLock` |
| Informe | `R/OrdersReportProjectApiTests.cs`, `TheAdvisorFilterFindsTheChargesOfTheProjectResponsible` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`, «Reglas duras»: el `Up` nunca borra ni pisa datos; TDD con RED y GREEN literales; no inventar.
- `CLAUDE.md`, «Convenciones del backend»: aislamiento por tenant en cada método de repositorio; auditoría en la misma transacción.
- `CLAUDE.md`, «Gotchas generales»: los `.cs` se editan con la herramienta de edición; rutas absolutas del worktree.
- `CLAUDE.md`, «Verificación»: el implementador corre unitarias e integración filtrada por nombre, con Kiri; el gate lo corre quien cierra la rama. La
  excepción de las tarjetas de Proyectos enumera sus tarjetas y **no incluye la 817**: rige la regla normal.
- `CLAUDE.md`, «Ejecución de planes: por bloques».
- `.claude/rules/build-y-despliegue.md`: expand/contract, y la migración se genera con el factory de diseño, sin `--startup-project`.
- `.claude/rules/sql-entre-modulos.md`: `OrdersReportSource` lee columnas de Proyectos por nombre; sus columnas se anotan ahí.
- `.claude/rules/projects.md`: todo cambio de un cobro va por el agregado y sube su `Version`; la auditoría lleva sólo nombres de campos; quien copie al
  responsable decide qué pasa al cambiarlo.
- `.claude/rules/invoicing.md`: el cobro se marca y se suelta por `IInvoicingProjectCharges`, nunca por SQL, y la marca va después del commit de la factura.
- `.claude/rules/pruebas-y-entorno-local.md`: la lógica va en unitarias; una prueba que baja la migración vuelve a la última antes de llamar a la API.

## 5. Archivos

**Crear**

- `P.Infrastructure/Persistence/Migrations/<fecha>_AddProjectChargeInvoicedResponsible.cs` y su `.Designer.cs`: la columna y el relleno.
- `T.IntegrationTests/ProjectChargeInvoicedResponsibleMigrationTests.cs`: qué filas se completan y que lo demás queda igual.

**Modificar en `src`**

- `P.Domain/ProjectCharge.cs`: el campo, los dos métodos que facturan, los dos que sueltan y sus `<summary>`.
- `P.Application/ProjectsPorts.cs`: `IProjectRepository.FindResponsibleAsync`.
- `P.Application/ProjectCharges.cs`: `ProjectChargeWriter` recibe el repositorio, `SetInvoiceAsync` y las dos listas de la auditoría.
- `P.Application/ProjectChargeElectronicInvoicing.cs`: marcar lee al responsable en cada intento.
- `P.Infrastructure/Persistence/ProjectsDbContext.cs`: la columna.
- `P.Infrastructure/Persistence/ProjectsRepositories.cs`: `FindResponsibleAsync`.
- `P.Infrastructure/Persistence/ProjectsUserReferenceProbe.cs`: la condición, el conteo y el `<summary>`.
- `P.Infrastructure/Persistence/Migrations/ProjectsDbContextModelSnapshot.cs`: lo regenera EF.
- `src/Bootstrapper/OrdersReportSource.cs`: `ChargeAdvisor`, la rama, el filtro y los comentarios que hablan del responsable.

**Modificar en pruebas**

- `T.UnitTests/ProjectChargeInvoicePaymentTests.cs` y `ProjectChargeElectronicInvoiceTests.cs`: las reglas del agregado.
- `T.UnitTests/ProjectChargeInvoicePaymentHandlerTests.cs` y `ProjectChargeElectronicInvoicingTests.cs`: de dónde sale el responsable.
- `T.UnitTests/ProjectsTestDoubles.cs`: `FakeProjectRepository.FindResponsibleAsync` y un `Snapshot(Project)` como el de `FakeProjectChargeRepository`.
- `T.UnitTests`, sólo el argumento nuevo del constructor de `ProjectChargeWriter`: `OutOfScopeChargeHandlerTests.cs`, `ProjectChargeDraftHandlerTests.cs`,
  `ProjectChargesHandlerTests.cs` y `ProjectPreInvoiceHandlerTests.cs`.
- Los demás que llaman a `SetInvoice` o `MarkInvoicedElectronically` en `T.UnitTests`, `T.IntegrationTests` y `R`: sólo el argumento nuevo. Los nombra el build.
- `T.IntegrationTests/ProjectsMigrationTests.cs`, `ProjectChargePersistenceTests.cs` y `ProjectsUserReferenceProbeTests.cs`.
- `R/OrdersReportProjectApiTests.cs` y, si hace falta un ayudante, `R/ReportingApiHarness.cs`.

**Documentos**

- `README.md`: «Cobros de proyectos» del informe de ventas (el responsable es el de cuando se facturó), «Proyectos (cambiar el nombre y el responsable)» (ya no
  mueve ventas) y, donde se describe la factura de un cobro, la migración y la ventana de §2.6.
- `.claude/rules/projects.md`: la viñeta de la 800 deja de decir «el responsable de hoy» y explica el congelado, `FindResponsibleAsync` y el nulo; la de la
  segunda excepción sigue remitiendo a `sql-entre-modulos.md`.
- `.claude/rules/sql-entre-modulos.md`: `invoiced_responsible_member_id` entra en la lista de `project_charges`, con el porqué del `COALESCE`.
- `docs/superpowers/specs/2026-12-22-project-sales-report-666-design.md`: D-3 dice que lo reemplaza esta tarjeta y cómo queda.

`docs/estado.md` no se toca en la rama. Al mergear, quien cierra quita de la fila de la 800 el aviso de no llevarla a `main` y anota el pendiente de §2.6.
`docs/glosario.md` no cambia.

## 6. Pasos

Cada paso deja su commit, con RED y GREEN literales. Si el fallo esperado es de compilación, el RED es la salida del build. Filtro:
`dotnet test <proyecto> --filter "FullyQualifiedName~<Prueba>"`; la integración, con `-e DOCKER_HOST=npipe://./pipe/kiri`. Los esperados son literales.

### Bloque A: la columna, el agregado y los dos caminos

1. **La columna, el relleno y la sonda (CA-5).**
   - `ProjectsMigrationTests.TheInvoicedResponsibleUpOnlyAddsTheColumnAndFillsIt`: exactamente dos operaciones. La primera es `AddColumnOperation` de
     `projects.project_charges.invoiced_responsible_member_id`, nula y sin valor por defecto. La segunda es un `SqlOperation` que empieza por
     `UPDATE projects.project_charges`, cuyo `SetColumns` es `["invoiced_responsible_member_id"]`, que lleva `invoiced_responsible_member_id IS NULL` y no
     lleva `DELETE`, `TRUNCATE` ni `DROP`.
   - `ProjectChargeInvoicedResponsibleMigrationTests.TheMigrationFillsOnlyTheInvoicedAndPaidCharges`: baja a `20261225141412_AddStoryDependencies`, inserta por
     SQL el proyecto A (responsable X) con cinco cobros, `Invoiced`, `Paid`, `Confirmed`, `Voided` y `Draft`, y el proyecto B de otra empresa (responsable Y) con
     uno `Invoiced`; todos con `version` 7 y `updated_at` del 2026-12-20. Migra a la última. Los dos primeros quedan con X, el de B con Y, y los otros tres en
     `NULL`. En los seis, `status`, `version`, `updated_at`, `invoice_number` y `base` quedan iguales.
   - `ProjectsUserReferenceProbeTests.TheFrozenResponsibleOfAnInvoicedChargeIsRetained`: un cobro de un proyecto de otro responsable, con sólo esa columna
     apuntando a Lina → retiene a Lina y no a Ada.

   Cambio: la propiedad, su columna, la migración con `dotnet ef migrations add AddProjectChargeInvoicedResponsible --project
   src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext -o Persistence/Migrations`, el `UPDATE` de §2.5 escrito a mano con su
   comentario, y la sonda. Todavía nadie escribe la propiedad.

2. **Leer al responsable vigente.** `ProjectChargePersistenceTests.TheResponsibleIsReadFromTheDatabaseAndNotFromTheContext`: en un scope se carga el proyecto con
   `FindAsync`; en otro, `Project.Update` cambia al responsable y guarda. En el primero, `FindAsync` devuelve todavía al anterior y `FindResponsibleAsync`, al
   nuevo. Con otra empresa, o con un id que no existe, da `null`.

   Cambio: el método en el puerto, en `ProjectRepository` y en el doble.

3. **El agregado y los dos caminos (CA-1, CA-3, CA-4).** Primero el agregado, en `ProjectChargeInvoicePaymentTests`:
   - `InvoicingKeepsTheResponsibleOfThatMoment`: uno `Confirmed` tiene `null`; `SetInvoice("FV-1024", IssuedOn, Ana, gate, Now)` → Ana.
   - `CorrectingTheInvoiceKeepsTheResponsible`: con otro número, y después con otra fecha, pasando a Beto → `true`, sube la versión y sigue Ana. Con los mismos
     valores y Beto → `false`, misma versión y Ana.
   - `PayingAndRemovingThePaymentKeepTheResponsible`: `SetPayment`, corregir el pago y `RemovePayment` → Ana siempre.
   - `RemovingTheInvoiceReleasesTheResponsibleAndTheNextInvoiceTakesTheNewOne`: `RemoveInvoice` → `null`; `SetInvoice` con Beto → Beto.
   - `InvoicingWithoutAResponsibleIsRejectedBeforeTouchingAnything`: `Guid.Empty` → `ArgumentException`, sigue `Confirmed` con la misma versión.

   En `ProjectChargeElectronicInvoiceTests`:
   - `TheMarkKeepsTheResponsibleAndRepeatingItDoesNotChangeIt`: marcar con Ana → Ana; repetir la misma factura con Beto → `false` y Ana; pagado, lo mismo.
   - `ReleasingTheInvoiceReleasesTheResponsible`: `ReleaseElectronicInvoice` → `null`; marcar otra con Beto → Beto. `Guid.Empty` se rechaza igual.

   Después los casos de uso, con los dobles que ya existen:
   - `ProjectChargeInvoicePaymentHandlerTests.TheManualInvoiceTakesTheResponsibleReadAfterTheLock`: en `OnChargeLock`, `_projects.Stored[0]` pasa a ser un `Snapshot`
     del proyecto actualizado con Beto → el cobro guardado tiene a Beto. Falla si el escritor usa el proyecto que cargó el handler.
   - `ProjectChargeInvoicePaymentHandlerTests.InvoicingAgainTakesTheNewResponsible`: facturar, cambiar al responsable, corregir el número (sigue el anterior),
     quitar la factura y facturar otra vez → el nuevo.
   - `ProjectChargeElectronicInvoicingTests.TheMarkTakesTheResponsibleOfTheProject`: el del proyecto guardado.
   - `ProjectChargeElectronicInvoicingTests.TheRetryReadsTheResponsibleAgain`: calco de `ALostVersionIsRetriedOnce`; al soltar, el proyecto pasa a ser un `Snapshot`
     con Beto → queda Beto.
   - Las dos escrituras de la factura, por los dos caminos, auditan `invoicedResponsibleMemberId` y nunca el id.

   Cambio: las dos firmas y las dos que sueltan, `ProjectChargeWriter`, `ProjectChargeElectronicInvoicing`, las listas de la auditoría y los llamadores de prueba.
   `ProjectChargePersistenceTests.TheInvoiceAndThePaymentSurviveTheRoundTrip` gana la afirmación del responsable: guardado al facturar, igual al pagar y `null`
   al quitar la factura.

### Bloque B: el informe y los documentos

4. **El informe (CA-1 a CA-5).** En `OrdersReportProjectApiTests`, con los montos A (4570000 en total) y B (5950000). El responsable se cambia por
   `Project.Update` y la unidad de trabajo reales, como `AnElectronicInvoiceIsOneSale` cambia el cobro.
   - `ChangingTheResponsibleKeepsWhatWasInvoicedAndMovesOnlyWhatComesAfter`: un proyecto del asesor con dos cobros. Se factura A, pasa al dueño y se factura B.
     `advisorId` del asesor trae sólo A, con su id y su correo; el del dueño, sólo B. En el resumen, `byAdvisor` es asesor 1 venta por 4570000 y dueño 1 venta por
     5950000 (CA-1).
   - `WhoSeesOnlyTheirOwnKeepsWhatTheyInvoicedAndGainsNothingOld`: el asesor, sin `reporting.all_advisors.read`. El proyecto 1 era suyo, se factura A y pasa al
     dueño; el proyecto 2 era del dueño, se factura B y pasa al asesor. Su lista y su resumen traen sólo A (CA-2).
   - `PayingOrCorrectingTheInvoiceKeepsWhoseSaleItIs`: facturado por el asesor y pasado al dueño, corregir el número, corregir la fecha, pagar y quitar el
     pago lo dejan en el asesor después de cada paso (CA-3, CA-4).
   - `InvoicingAgainCountsForTheResponsibleOfThatMoment`: facturar, pasar al dueño, quitar la factura (no sale) y facturar → sale una vez, del dueño.
   - `AnInvoicedChargeWithoutAFrozenResponsibleFollowsTheProject`: facturado y con la columna en `NULL` por SQL, como lo deja un pod viejo → sale en la lista, en el
     filtro del responsable vigente y en el ranking; corregir su número no lo mueve; al cambiar al responsable, pasa al nuevo (CA-5 y §2.6).

   El RED de las cuatro primeras es de comportamiento: la venta sale a nombre del nuevo. La última pasa con el SQL de hoy: fija el respaldo, y se ve en rojo
   quitando el `COALESCE`. `OnlyProjectChargesCarryTheProjectId` sigue verde sin tocarla: fija que la fila no gana campos.

   Cambio: `ChargeAdvisor`, la rama, el filtro y los comentarios.

5. **Cierre,** en un commit `docs:` con los documentos de la sección 5. No queda «responsable de hoy» en `README.md` ni en `.claude/rules/`.

   Después corren completos `Modules.Projects.UnitTests`, `Bootstrapper.UnitTests` y `ArchitectureTests`, y una vez las clases de integración
   `OrdersReportProjectApiTests`, `ProjectChargePersistenceTests`, `ProjectsUserReferenceProbeTests`, `ProjectsMigrationTests` y
   `ProjectChargeInvoicedResponsibleMigrationTests`. Compilan todos los proyectos de prueba tocados.

| Criterio | Pasos |
| --- | --- |
| CA-1 | 2, 3, 4 |
| CA-2 | 4 |
| CA-3 | 3, 4 |
| CA-4 | 3, 4 |
| CA-5 | 1, 4 |

**Riesgo al traer `develop`:** hay dos ramas de Proyectos con migraciones sin mergear, `feat/project-schedule-baseline-788` (`20261225145416_AddScheduleBaseline`) y
`feat/project-phase-delivery-802` (`20261225150545_AddEpicDelivery`). Las dos tocan el snapshot, `ProjectsDbContext` y `ProjectsUserReferenceProbe`. El snapshot no se
resuelve a mano: se quita la migración propia, se trae `develop` y se genera otra vez, volviendo a escribir el `UPDATE`. En la sonda se conservan las condiciones de
todas y se corrige el conteo del `<summary>`. La prueba del relleno baja a una migración con id fijo, anterior a todas: sigue sirviendo.

## 7. Atajos prohibidos

- Congelar `project.ResponsibleMemberId` del proyecto que ya estaba cargado, en cualquiera de los dos caminos.
- Escribir la columna con SQL o `ExecuteUpdate` al facturar, o desde `OrdersReportSource`.
- Volver opcional el parámetro del responsable para no tocar las pruebas que llaman a los dos métodos.
- Asignarlo también al corregir o al pagar.
- Dejar el `COALESCE` en el `SELECT` y no en el filtro, o escribir la expresión dos veces.
- Filtrar los cobros con la columna nula, o ponerla `NOT NULL` o con un `CHECK` en esta release.
- Rellenar sin `IS NULL`, tocar `version` o `updated_at` en la migración, o completar cobros sin factura.
- Agregar el responsable congelado a un DTO, al evento o a un puerto de Facturación.
- Resolver a mano el choque del snapshot.
- Escribir las pruebas del informe cambiando la columna por SQL en vez de facturar. La excepción es la del pod viejo.

## 8. Lo que queda al criterio del implementador

- Los nombres de los ayudantes privados y de prueba, y si cambiar al responsable en `R` es un ayudante del harness o de la clase.
- Si la asignación comparte un método privado entre los dos caminos.
- El orden del parámetro nuevo en el constructor de `ProjectChargeWriter`.
- Si los casos del agregado van en una teoría o separados, mientras no falte ninguno.
- El texto de los comentarios y de los documentos, mientras digan lo de §2.

Risk: medio. La migración es aditiva y sólo llena una columna nueva, pero el informe cambia de dónde saca al vendedor, que decide qué ventas ve cada asesor. Lo cubren las pruebas de alcance del paso 4 y el respaldo de §2.6.
