# Proyectos: marcar un hito como cobrable y anular cobros

Tarjeta 633 (Trello, `[backend]`): <https://trello.com/c/5pW028SW>. Rebanada 2 de 21. Rama `feature/projects-charge-milestone-633`, desde
`develop` `6c1a57e42`, que ya trae la 631. Habilita la tarjeta frontend 634: <https://trello.com/c/1SblQVc2>.

Risk: medio. Es la primera escritura de dinero de Proyectos: un doble clic podría cobrar dos veces el mismo hito. Lo mitigan un candado por
empresa, dos índices únicos parciales y las pruebas de los pasos 2 y 8. La migración sólo crea tablas.

## 1. Qué y por qué

Copia literal de la tarjeta:

> **Qué y por qué.** Cuando llega el momento de un hito, se marca como cobrable y nace su cobro. Si fue un error, se anula con motivo.
> Rebanada 2 de 21.
>
> **Contrato aprobado por el owner (2026-12-22):** bajo `/api/v1/tenants/{tenantId}`, todo propuesto, con `projects.billing.manage`.
> - `POST /projects/{id}/milestones/{milestoneId}/charge` y `POST /projects/{id}/support/charge` → 201 con el cobro.
> - `POST /projects/{id}/milestones/{milestoneId}/void` {`reason`}: anula un hito que sigue pendiente.
> - `POST /projects/{id}/charges/{chargeId}/void` {`reason`}, con `If-Match` sobre la versión del cobro.
> - Cobro: `id`, `number`, `kind` (`Milestone`, `Support`, `Executed`, `OutOfScope`), `status` (`Draft`, `Confirmed`, `Invoiced`, `Paid`,
>   `Voided`), `concept`, montos, `milestoneId`, `periodFrom`, `periodTo`, `invoice`, `payment`, `voidReason`, `voidedAt`, `createdAt`,
>   `createdByName`, `allowedActions[]`, `version`. Cada `null` = no aplica todavía.
> - Errores: 409 `projects.charge.milestone_already_charged`; 404 `projects.milestone.not_found` y `projects.charge.not_found`; 422
>   `validation.failed` en `reason`; 422 `projects.charge.invoiced`, `projects.charge.paid` y `projects.charge.already_voided`; 412
>   `concurrency.conflict` y 428.
> - Lo que no cambia: pedidos y POS. Un cobro nunca crea un pedido.
>
> **Fuera de esta rebanada:** factura y pago (3), hitos por fecha automáticos (5).
>
> **Decisiones pendientes del owner:** ninguna.

Criterios de aceptación, numerados para citarlos en la sección 6:

- **CA-1.** Dos clics a la vez dejan un solo cobro; el segundo responde 409.
- **CA-2.** Lo anulado queda en el historial con su motivo, no cuenta como «por cobrar» y el hito se puede volver a marcar.
- **CA-3.** Los hitos de entrega y de cierre también se marcan a mano (decisión del owner, P2).
- **CA-4.** No nace ningún pedido.
- **CA-5.** Marcar y anular quedan en la auditoría.

Prototipo: https://claude.ai/artifact/88U7kvKxj1XC6NX3N1BqjL, mesa 15 (Cobros)
Necesidad: https://trello.com/c/fU1UAO7s
Evidencia: API

## 2. Diseño

### Decisiones/desviaciones

**Desviaciones del contrato aprobado: ninguna.** Rutas, permiso, campos y códigos son los de la tarjeta. Tampoco hay atajos ni permisos
nuevos. Lo que sigue es lo que el contrato no fija; el owner lo ve en Code Review.

- **D-1. `chargeId` es el cobro más reciente del hito (o del soporte), también si está anulado.** `null` queda sólo para lo que nadie ha
  tocado. Así la pantalla sabe que un hito está anulado sin buscar en la lista, y «por cobrar» conserva su regla de la 631: suma lo que
  tiene `chargeId` en `null`. «Más reciente» es el de `number` mayor.
- **D-2. Anular un hito pendiente crea un cobro que nace `Voided`,** con número, motivo y los montos del hito. Es la única forma de que
  quede en `charges[]`, que es el historial del contrato. Volver a marcarlo crea otro cobro; el anulado no se toca.
- **D-3. Lo anulado no vuelve a «por cobrar» al anularse.** Vale para el hito anulado y para el cobro anulado. Al marcarlo de nuevo cuenta
  en `charged`. Una rebanada posterior ya lo supone: un hito anulado no se vuelve a marcar solo (tarjeta 640).
- **D-4. Un cobro marcado nace `Confirmed`.** `Draft` es de los borradores por horas (rebanada 9). `Invoiced` y `Paid` los escribe la
  rebanada 3, pero aquí ya se rechaza anularlos.
- **D-5. `number` es un consecutivo entero por empresa,** sin prefijo: el contrato no define uno. Como los demás contadores del repo, es por
  empresa y no por proyecto, para que identifique un cobro en los informes. Si el alta falla, el número vuelve.
- **D-6. `allowedActions` cubre cada botón sin reglas en la pantalla.** Los valores van en PascalCase, como en el tablero:
  - En la raíz, lo que se puede hacer con lo que tiene `chargeId` en `null`: `ChargeMilestone` y `VoidMilestone` si queda algún hito así, y
    `ChargeSupport` si el soporte está así.
  - En cada cobro: `Confirmed` da `Void`. `Voided` da `Charge` (volver a marcar, por la ruta del hito o del soporte) sólo si es el más
    reciente de su hito o del soporte. Los demás, vacío.
- **D-7. El soporte pendiente no se puede anular sin cobrarlo antes,** porque el contrato no trae esa ruta. Se marca y se anula su cobro.
- **D-8. Un proyecto sin soporte con precio responde 404 `projects.milestone.not_found`** en `support/charge`. Es el código del contrato para
  «eso no está en el plan». Un proyecto en blanco responde lo mismo en las tres rutas del plan.
- **D-9. Marcar dos veces el soporte también es 409 `projects.charge.milestone_already_charged`,** como lo agrupa el contrato de la necesidad.
- **D-10. Anular un hito que ya tiene un cobro vivo es 409 `projects.charge.milestone_already_charged`:** ya no está pendiente. Si ya está
  anulado es 422 `projects.charge.already_voided`.
- **D-11. `invoice` y `payment` salen siempre `null`,** sin columnas ni forma propia. La rebanada 3 crea las dos cosas junto con quien las
  escribe. `periodFrom` y `periodTo` también salen `null`, sin columnas, hasta la rebanada 9.
- **D-12. Los montos del cobro son `base`, `taxableBase`, `exemptBase`, `taxAmount` y `total`,** con los nombres del hito. Se copian de lo
  congelado al marcar. `currency` se guarda en la fila, porque un monto sin moneda no se puede leer después, pero no viaja en el cobro: ya
  está en la raíz de `GET …/billing`.
- **D-13. Las dos rutas de anular responden 200 con el cobro.** El contrato no fija el status y no hay nada que crear para el cliente.
- **D-14. El `Location` del 201 es `/projects/{id}/billing`,** porque `GET …/charges/{chargeId}` llega en la rebanada 9.
- **D-15. Se puede cobrar y anular con el proyecto pausado.** La pausa congela el tablero, y el contrato no trae ese error.
- **D-16. `createdByName` es quien marcó.** Es `null` si quien llama no tiene membresía activa en la empresa, como `pausedByName`. Quién anuló
  queda en la auditoría.
- **D-17. El motivo es obligatorio, de hasta 500 caracteres,** medido recortado. Es el tope de Préstamos y de POS.
- **D-18. Auditoría por `IProjectsAuditPublisher`, no por `IAuditRecorder`.** El encargo nombraba el segundo, pero su implementación acumula en
  `TenancyDbContext`, que `ProjectsUnitOfWork` no guarda: la fila se perdería sin error. El de Proyectos es la auditoría atómica del módulo.

**Qué cambia de la 631:**

| Decisión de la 631 | Con esta tarjeta |
| --- | --- |
| D-1, sin tablas y `charges[]` vacío | Se crea `project_charges`. `charges[]` trae todos los cobros, también los anulados, del más nuevo al más viejo |
| D-2, `ProjectChargeDto` sólo con `id` | Lleva todos los campos del contrato |
| D-6, `support.chargeId` `null` | Se llena con la regla D-1 |
| D-7, totales | La regla de `agreed` y `pending` no cambia. `charged` suma la base de `Confirmed`, `Invoiced` y `Paid`; `paid`, la de `Paid` |
| D-8, `allowedActions` vacío | Se llena con D-6 |
| D-9, `version` 0 | **No cambia.** Es la versión de los ajustes de cobro, que siguen sin fila. La del cobro viaja en cada cobro |
| D-3, D-4, D-5, D-10, D-11, D-12 y D-13 | No cambian. Una fase opcional agregada después sigue sin salir y por eso no se puede cobrar (rebanada 17) |

### Términos (copiados de la tarjeta)

- **Cobro** (`ProjectCharge`): lo que se le cobra al cliente de un **Proyecto** en un momento dado, antes y después de facturarlo.
  _Evitar:_ cuenta de cobro. Nuevo.

Ya está en `docs/glosario.md` desde la 631, junto a **Plan de pagos** e **Hito** (`ProjectMilestone`), **Por cotización** (`Fixed`) y **Por lo
ejecutado** (`Executed`). La rama no toca el glosario.

### Piezas

| Pieza | Capa | Nombre |
| --- | --- | --- |
| Cobro, tipo, estado y montos | `Modules.Projects.Domain` | `ProjectCharge`, `ProjectChargeKind`, `ProjectChargeStatus`, `ProjectChargeAmounts` |
| Códigos de error | `Modules.Projects.Domain` | `ProjectsErrorCodes` |
| Repositorio y consecutivo | `Modules.Projects.Application` (puertos) | `IProjectChargeRepository`, `IProjectChargeNumberGenerator` |
| Lectura del plan, compartida | `Modules.Projects.Application` | `ProjectBillingPlanReader` |
| Casos de uso | `Modules.Projects.Application` | `ChargeProjectMilestone`, `ChargeProjectSupport`, `VoidProjectMilestone`, `VoidProjectCharge` (`Command` y `Handler` de cada uno) |
| Motivo | `Modules.Projects.Application` | `VoidProjectChargeRequest`, `VoidProjectChargeValidator` |
| Acciones | `Modules.Projects.Application` | `ProjectBillingAction`, `ProjectChargeAction` |
| Cobro como lo dibuja la pantalla | `Modules.Projects.Application` | `ProjectChargeComposer`, `ProjectChargeDto` |
| Persistencia | `Modules.Projects.Infrastructure` | `ProjectChargeRepository`, `ProjectChargeNumberGenerator`, `ProjectChargeNumberCounter`, migración `AddProjectCharges` |
| Rutas | `Modules.Projects.Api` | cuatro `MapPost` en `ProjectsEndpoints` |
| Registro | `Bootstrapper/Registration` | `ProjectsRegistration` |

`ProjectCharge` es un agregado aparte de `Project`, como `TimeEntry`: cobrar no sube la versión del tablero ni choca con mover historias. Se
crea con dos fábricas, una para el cobro marcado y otra para el hito anulado, y tiene un solo cambio, `Void(reason, now)`.

### Tablas

Migración `AddProjectCharges`, en el esquema `projects`. Su `Up` sólo crea tablas, índices y la llave foránea.

`project_charges`:

| Columna | Tipo | Nota |
| --- | --- | --- |
| `id`, `tenant_id`, `project_id` | `uuid` | FK a `projects.projects`, `NoAction`, sin navegación |
| `number` | `bigint` | consecutivo de la empresa |
| `kind`, `status` | `varchar(16)` | por nombre, sin CHECK, como los demás enums del módulo |
| `concept` | `varchar(200)` | nombre congelado del hito (una fase admite 200); en el soporte, «Soporte» |
| `currency` | `varchar(3)` | la del plan |
| `base`, `taxable_base`, `exempt_base`, `tax_amount` | `numeric(18,2)` | `total` no se guarda: es `base + tax_amount` |
| `milestone_id` | `uuid` nulo | referencia blanda al hito congelado; nulo en el soporte |
| `void_reason` | `varchar(500)` nulo | |
| `voided_at` | `timestamptz` nulo | |
| `created_by_member_id` | `uuid` nulo | membresía de quien marcó |
| `version` | `bigint` | token de concurrencia, desde 1 |
| `created_at`, `updated_at` | `timestamptz` | |

Índices, cada uno con su nombre en una constante de `ProjectsDbContext`:

- `IX_project_charges_live_milestone`: único en (`project_id`, `milestone_id`), con `milestone_id IS NOT NULL AND status <> 'Voided'`.
- `IX_project_charges_live_support`: único en (`project_id`), con `kind = 'Support' AND status <> 'Voided'`.
- `IX_project_charges_tenant_number`: único en (`tenant_id`, `number`).
- `IX_project_charges_tenant_project`: en (`tenant_id`, `project_id`), para la lista.

`project_charge_number_counters`: `tenant_id` (PK) y `next_value` (`bigint`). Sólo la escribe `ProjectChargeNumberGenerator`.

**Rollout.** Es aditiva: un pod viejo no lee ni escribe estas tablas y sigue respondiendo `charges: []`. El purgador de un pod viejo no
conoce la tabla, y la FK le impediría borrar una empresa que ya tenga cobros; pasa sólo durante el rollout y no borra nada a medias. El
backend se despliega antes que el frontend.

### Marcar, en orden

Vale para el hito y para el soporte.

1. `ProjectsAuthorization.EnsureAsync` con `ProjectsPermissions.BillingManage`: 403 `authorization.denied` y después 403
   `tenancy.module_not_enabled`.
2. Proyecto en el tenant, o 404 `projects.project.not_found`.
3. El plan por `ProjectBillingPlanReader`. Sin ese hito, o sin soporte, 404 `projects.milestone.not_found`.
4. Se abre la transacción y se pide el consecutivo. El `UPDATE … RETURNING` deja bloqueada la fila del contador de la empresa hasta el
   commit.
5. **Ya con el candado,** se lee el cobro más reciente de ese hito. Si está vivo, 409 `projects.charge.milestone_already_charged`. Salir sin
   commit devuelve el número.
6. Se crea el cobro, se publica la auditoría, se guarda y se confirma.
7. Se devuelve el cobro armado por `ProjectChargeComposer`.

El orden de los pasos 4 y 5 es la idempotencia. El segundo clic espera al primero, ve su cobro y responde 409. Los índices únicos parciales
son la red. Si dos inserciones leyeran sin candado, podría saltar primero el índice del número, y el segundo clic recibiría otro error.

`ProjectsUnitOfWork` traduce los dos índices parciales, por su nombre, a `ResourceConflictException` con ese código. El del número se traduce a
412 `concurrency.conflict`, como los otros índices de carrera del módulo.

### Anular

- **Hito pendiente:** 403, motivo (422 `validation.failed` con `errors.reason`), proyecto 404, hito 404. Después, con la misma transacción y el
  mismo candado de marcar: cobro vivo, 409; ya anulado, 422 `projects.charge.already_voided`; sin cobro, nace el anulado (D-2). El candado
  también ordena anular y marcar a la vez.
- **Cobro:** el endpoint exige `If-Match` (428) antes del handler. Luego 403, motivo 422, proyecto 404, cobro 404 (la búsqueda va por tenant,
  proyecto e id), versión distinta 412, y el agregado: `Voided` 422 `projects.charge.already_voided`, `Invoiced` 422
  `projects.charge.invoiced`, `Paid` 422 `projects.charge.paid`. Dos anulaciones a la vez las separa el token de concurrencia: la segunda es
  412. Un cobro `Draft` no se puede crear todavía; cómo se descarta lo decide la rebanada 9.

### Auditoría

En el mismo `SaveChanges` que el cambio, con los nombres de los campos y nunca los montos ni el motivo:

| Acción | Recurso | Cuándo |
| --- | --- | --- |
| `projects.charge.created` | `charge`, id del cobro | Marcar un hito o el soporte |
| `projects.charge.voided` | `charge`, id del cobro | Anular un cobro |
| `projects.milestone.voided` | `milestone`, id del hito | Anular un hito pendiente |

### Lectura

`GetProjectBillingHandler` lee los cobros del proyecto en una consulta y los nombres en una sola llamada a
`IProjectsMemberDirectory.FindNamesAsync`. La rama que hoy decide entre proyecto en blanco y plan congelado pasa a
`ProjectBillingPlanReader`, para que leer y marcar usen la misma. El plan sigue saliendo sólo de `IProjectsBillingPlanSource`.

### Alternativas descartadas

- **Camino corto: sólo el índice único, sin candado.** Con dos clics, los dos calculan el mismo número y Postgres reporta el índice que toque
  primero. El 409 del contrato quedaría al azar.
- **Camino corto: sólo comprobar antes de insertar.** No separa dos peticiones a la vez.
- **Una columna «anulado» del hito, en Projects o en la cotización.** La cotización aprobada no cambia, y el historial quedaría en dos sitios.
- **Que lo anulado vuelva a «por cobrar».** Contradice CA-2.
- **`allowedActions` dentro de cada hito.** Es un campo que el contrato aprobado no trae. Con D-1 y D-6 no hace falta.
- **Subir la versión del proyecto al cobrar.** Cobrar chocaría con quien mueve historias, contra la arquitectura aprobada.
- **`MAX(number) + 1`.** El repo numera con contador y candado de fila.
- **Crear ya las columnas de factura, pago y período.** Fijaría columnas sin nadie que las escriba.
- **Un evento de outbox.** Nadie lo consume en esta rebanada.

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| `ProjectCharge` | `src/Modules/Projects/Modules.Projects.Domain/TimeEntry.cs` (entidad fuera del agregado) y `src/Modules/Loans/Modules.Loans.Domain/LoanCapitalPayment.cs` (anular con motivo) |
| Puertos | `src/Modules/Projects/Modules.Projects.Application/ProjectsPorts.cs` (`ITimeEntryRepository`) y `src/Modules/Purchases/Modules.Purchases.Application/Ports.cs` (`IPurchaseOrderNumberGenerator`) |
| Transacción en un handler | `src/Modules/Projects/Modules.Projects.Application/ServiceTypes.cs` y `src/Modules/Purchases/Modules.Purchases.Application/CreatePurchaseOrder.cs` |
| Handlers con auditoría | `src/Modules/Projects/Modules.Projects.Application/ProjectTimeEntries.cs` |
| Validador del motivo | `src/Modules/Loans/Modules.Loans.Application/VoidCapitalPayment.cs`, con los textos en español como `ProjectWriteRules.cs` |
| Versión del cobro | `src/Modules/Projects/Modules.Projects.Application/ProjectStories.cs` (`ProjectVersions`) |
| Acciones permitidas | `src/Modules/Projects/Modules.Projects.Application/ProjectStories.cs` (`ProjectBoardAction`) |
| `ProjectChargeComposer` | `src/Modules/Projects/Modules.Projects.Application/ProjectTimeEntries.cs` (`TimeEntryListComposer`) |
| Consecutivo | `src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchaseOrderNumberGenerator.cs` |
| Mapeo y contador | `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsDbContext.cs` (`ConfigureTimeEntry`) y `src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchasesDbContext.cs` (`ConfigureCounter`) |
| Repositorio | `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsRepositories.cs` (`TimeEntryRepository`) |
| Traducción de índices | `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsUnitOfWork.cs` (`ProjectQuotationIndex`) |
| Rutas | `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs` (`LogTimeEntryAsync`, `PauseAsync`) |
| Prueba de la migración | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsMigrationTests.cs` (`TheTimeTrackingUpOnlyCreatesTheTwoTimeTables`) |
| Prueba del índice | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectPersistenceTests.cs` (`ASecondProjectForTheSameQuotationIs409`) |
| Prueba de dos clics | `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsFromQuotationApiTests.cs` (`TwoCreationsAtOnceLeaveOneProject`) |
| Pruebas del handler y HTTP | `ProjectBillingHandlerTests.cs` y `ProjectBillingApiTests.cs`, de la 631 |

## 4. Reglas del repo que aplican

De `CLAUDE.md`:

- **El `Up` de una migración nunca borra datos.** Se revisa y se le informa al owner antes del merge, aunque no borre.
- **Traducir errores de base va en Infrastructure,** por nombre de índice y no sólo por `23505`. Una prueba que pasa por la consulta previa
  del handler no ejercita el índice: hay que saltarla.
- **Aislamiento de tenant, doble capa.** 403, nunca 404. Todo método de repositorio recibe `tenantId`.
- **Texto libre lleva validador de FluentValidation aunque el dominio valide.** Ningún status se arma a mano en un handler.
- **Auditoría en la misma transacción.** Una prueba que sólo mira el status deja pasar el efecto que importa.
- **Un permiso nuevo necesita dos mitades.** Aquí no hay permiso nuevo: `projects.billing.manage` y su política ya existen.
- **Backend for frontend:** el motivo de cada decisión discutible va en el DTO. Los enums viajan por nombre y las colecciones, completas.
- **TDD con evidencia literal** de RED y GREEN. El implementador no corre el gate.
- **Textos al usuario en español colombiano, tuteando.** Los mensajes de excepción van en inglés. Los `.cs` se editan con la herramienta de
  edición.

De `.claude/rules/` y de las pruebas:

- `projects.md`: el dinero sale sólo por `IProjectsBillingPlanSource` y de lo congelado; el tablero no muestra dinero.
- `build-y-despliegue.md`: migración expand/contract, generada con el factory de diseño
  (`dotnet ef migrations add AddProjectCharges --project src/Modules/Projects/Modules.Projects.Infrastructure --context ProjectsDbContext -o Persistence/Migrations`).
- `pruebas-y-entorno-local.md`: el stub no concede permisos de Proyectos; se piden por `X-Permissions`. En Windows, una corrida a mano lleva
  `-e DOCKER_HOST=npipe://./pipe/kiri`.
- `sql-entre-modulos.md`: no se agrega SQL entre módulos. El SQL del contador toca sólo el esquema `projects`.
- `tenancy-y-servicios.md`: cada tabla con `tenant_id` entra al purgador, o `TenantDeletionCoverageTests` falla.
- `ProjectsUserReferenceProbe`: una columna nueva con un id de membresía entra ahí.
- `tests/ArchitectureTests`: no se modifica ningún archivo. El conteo de permisos sigue en 155 y `ProjectsLayerTests` no cambia.
  `CompositionRootTests` exige que cada comando tenga su handler registrado, así que el registro va en el mismo commit que el comando. No hay
  workers nuevos: `MultiReplicaInventory` no cambia.
- Evidencia (`docs/evidencia.md` del plugin `qcode-dev-ai` 0.36.0): `.json` en `TestResults/evidencia/`, escritos por las pruebas con
  `tests/Shared/ApiEvidence.cs`, sólo con datos de seed.

## 5. Archivos

Crear:

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Projects/Modules.Projects.Domain/ProjectCharge.cs` | El cobro, su tipo, estado y montos, y la regla de anular |
| `src/Modules/Projects/Modules.Projects.Application/ProjectBillingPlanReader.cs` | El plan de un proyecto, en blanco o congelado, para leer y marcar |
| `src/Modules/Projects/Modules.Projects.Application/ProjectCharges.cs` | Los cuatro comandos, sus handlers y el validador del motivo |
| `src/Modules/Projects/Modules.Projects.Application/ProjectChargeComposer.cs` | El cobro con nombre de quien lo creó y acciones permitidas |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectChargeRepository.cs` | Lista, búsqueda y cobro más reciente de un hito o del soporte |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectChargeNumberGenerator.cs` | El consecutivo por empresa, con candado de fila |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectChargeNumberCounter.cs` | La fila del contador, para que la migración cree la tabla |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/Migrations/<fecha>_AddProjectCharges.cs` y su `.Designer.cs` | Las dos tablas nuevas |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectChargeTests.cs` | Pruebas del cobro |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectChargesHandlerTests.cs` | Pruebas de los cuatro casos de uso |
| `tests/Modules/Projects/Modules.Projects.UnitTests/VoidProjectChargeValidatorTests.cs` | Pruebas del motivo |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectChargePersistenceTests.cs` | Índices, consecutivo y concurrencia contra Postgres |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectChargesApiTests.cs` | Pruebas HTTP con evidencia |

Modificar:

| Archivo | Responsabilidad |
| --- | --- |
| `src/Modules/Projects/Modules.Projects.Domain/ProjectsErrorCodes.cs` | Los cuatro códigos `projects.charge.*` de 409 y 422 |
| `src/Modules/Projects/Modules.Projects.Application/ProjectsPorts.cs` | Los dos puertos |
| `src/Modules/Projects/Modules.Projects.Application/ProjectsNotFound.cs` | 404 de hito y de cobro |
| `src/Modules/Projects/Modules.Projects.Application/ProjectsAuditActions.cs` | Tres acciones y dos recursos |
| `src/Modules/Projects/Modules.Projects.Application/ProjectBilling.cs` | Lee los cobros, llena `chargeId`, totales y acciones |
| `src/Modules/Projects/Modules.Projects.Application/ProjectBillingDtos.cs` | `ProjectChargeDto` completo y los comentarios al día |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsDbContext.cs` | Mapeo de las dos tablas y nombres de índices |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/Migrations/ProjectsDbContextModelSnapshot.cs` | Lo regenera la migración |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsUnitOfWork.cs` | Traducción de los tres índices únicos |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsTenantDataPurger.cs` | Las dos tablas, los cobros antes que los proyectos |
| `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsUserReferenceProbe.cs` | `created_by_member_id` retiene al usuario |
| `src/Modules/Projects/Modules.Projects.Infrastructure/ProjectsInfrastructureExtensions.cs` | Registro del repositorio y del consecutivo |
| `src/Modules/Projects/Modules.Projects.Api/ProjectsEndpoints.cs` | Las cuatro rutas con sus respuestas declaradas |
| `src/Bootstrapper/Registration/ProjectsRegistration.cs` | Los cuatro handlers, el lector del plan y el compositor |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectsTestDoubles.cs` | Dobles de los dos puertos |
| `tests/Modules/Projects/Modules.Projects.UnitTests/ProjectBillingHandlerTests.cs` | Constructor nuevo, acciones y totales con cobros |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectBillingApiTests.cs` | `allowedActions` deja de estar vacío en un proyecto con hitos |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsQuotationSeed.cs` | Parámetro opcional para que «Cierre» use el disparador `Closing` |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsMigrationTests.cs` | El `Up` sólo crea las dos tablas |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsTenantDataPurgerTests.cs` | Las dos tablas, con filas |
| `tests/Modules/Projects/Modules.Projects.IntegrationTests/ProjectsUserReferenceProbeTests.cs` | Quien marcó un cobro se retiene |
| `README.md` | Sección «Proyectos (plan de cobro)»: rutas, cobro, errores y migración |
| `.claude/rules/projects.md` | Regla: el candado del consecutivo va antes de leer el cobro del hito |

`docs/estado.md`, su registro y `docs/glosario.md` no se tocan en la rama.

## 6. Pasos

Cada paso escribe primero la prueba, la ve fallar y después hace el cambio. Un commit por paso. Las corridas van filtradas por nombre, en
primer plano, y el implementador no corre el gate. Si el RED es de compilación, la evidencia es la salida del build.

Los montos son los literales de la siembra `Fixed` de la 631, en `USD`: Anticipo 4000000 (gravada 3000000, exenta 1000000, IVA 570000, total
4570000), Entrega de Descubrimiento 5000000, Cierre 1000000, App móvil 2000000 y Soporte 500000 (IVA 95000, total 595000). `agreed` es
12500000.

### Bloque A: el cobro y sus tablas

1. **El cobro.** Pruebas en `ProjectChargeTests`:
   - `AMarkedChargeIsConfirmedWithTheFrozenAmounts`: `Confirmed`, versión 1, concepto, moneda y montos dados, sin motivo ni fecha de anulado.
   - `AVoidedMilestoneIsBornVoidedWithItsReason`: `Voided`, motivo recortado y `VoidedAt` igual a `CreatedAt`.
   - `VoidingKeepsTheReasonAndRaisesTheVersion`: pasa a `Voided`, con motivo y fecha, y versión 2.
   - `VoidingTwiceIsAlreadyVoided`: `projects.charge.already_voided`, y el primer motivo no cambia.

   Cambio: `ProjectCharge.cs` y los códigos. Anular uno facturado o pagado se prueba en el paso 9, porque nada escribe esos estados todavía.
2. **Las tablas y sus índices (CA-1).** Pruebas:
   - `ProjectsMigrationTests.TheProjectChargesUpOnlyCreatesTheTwoChargeTables`: sólo operaciones de crear sobre `project_charges` y
     `project_charge_number_counters`; ninguna borra, altera ni corre SQL.
   - `ProjectChargePersistenceTests.ASecondLiveChargeOfTheSameMilestoneIs409`: guarda por el repositorio dos cobros vivos del mismo hito, con
     números distintos y sin pasar por el handler, y recibe `projects.charge.milestone_already_charged`.
   - `ASecondLiveSupportChargeIs409`: lo mismo con el soporte.
   - `AVoidedChargeLeavesItsMilestoneFree`: con el primero anulado, el segundo entra.
   - `TheSameChargeNumberTwiceIs412`: `concurrency.conflict`, para que un choque de número no se confunda con el del hito.

   Cambio: mapeo, migración, repositorio y traducción en `ProjectsUnitOfWork`. Los dos índices sobre `project_id` usan la sobrecarga de
   `HasIndex` con nombre: sin ella EF los trata como uno solo.
3. **El consecutivo.** Pruebas en `ProjectChargePersistenceTests`:
   - `TheNumberIsConsecutiveInTheTenantAndReturnsIfNotCommitted`: 1 y 2 en una empresa, 1 en la otra, y sin commit el número se repite.
   - `TheNumberNeedsATransaction`: sin transacción lanza `InvalidOperationException`.

   Cambio: `ProjectChargeNumberGenerator`.
4. **Eliminar la empresa y retener al usuario.** Pruebas:
   - `ThePurgeLeavesNoProjectsRowOfTheTenantAndKeepsTheOther`: la lista suma las dos tablas y las dos llegan con filas.
   - `ProjectsUserReferenceProbeTests.WhoMarkedAChargeIsRetained`: su membresía en `created_by_member_id` lo retiene; otra persona, no.

   Cambio: el purgador y la sonda.

### Bloque B: los casos de uso (sin contenedores)

Los comandos se registran en `ProjectsRegistration` en el mismo commit que los crea.

5. **Marcar (CA-3 y CA-5).** Pruebas en `ProjectChargesHandlerTests`:
   - `EveryTriggerCanBeMarkedByHand`, teoría con `Approval`, `PhaseDelivery`, `Closing` y `Date`: nace un `Confirmed` de tipo `Milestone` con el
     nombre y los montos del hito, y `CreatedByName` de quien llama.
   - `TheSupportIsChargedAsSupport`: tipo `Support`, concepto «Soporte», `MilestoneId` nulo y total 595000.
   - `AMilestoneOutsideThePlanIsNotFound`: id desconocido, proyecto en blanco y proyecto sin soporte dan `projects.milestone.not_found`.
   - `AMilestoneWithALiveChargeIsAlreadyCharged`: 409 y no queda auditoría.
   - `ChargingIsAudited`: una entrada `projects.charge.created` sobre el id del cobro.
   - `WithoutBillingManageOrInAnotherTenantNothingIsCharged`: `authorization.denied` en los cuatro comandos.
   - `APausedProjectCanBeCharged`.

   Cambio: `ProjectBillingPlanReader`, el compositor, los dos comandos de marcar, sus puertos, dobles y registros.
6. **Anular (CA-2 y CA-5).** Pruebas:
   - `VoidProjectChargeValidatorTests.TheReasonIsRequiredAndFitsIn500Characters`: vacío, espacios y 501 fallan en `Reason`; 500 pasa.
   - `VoidingAPendingMilestoneLeavesAVoidedCharge`: `Voided` con su motivo, y la entrada `projects.milestone.voided` sobre el id del hito.
   - `VoidingAMilestoneWithALiveChargeIsAlreadyCharged` y `VoidingAVoidedMilestoneIsAlreadyVoided`.
   - `VoidingAChargeKeepsItsReason`: `Voided`, motivo, y la entrada `projects.charge.voided`.
   - `AStaleChargeVersionIsAConflict`: `concurrency.conflict`, y el cobro sigue `Confirmed`.
   - `AChargeOfAnotherProjectIsNotFound`: `projects.charge.not_found`.
   - `AVoidedMilestoneCanBeMarkedAgain`: nace otro cobro y el anulado conserva su motivo.

   Cambio: los dos comandos de anular y el validador.
7. **El plan con cobros (CA-2).** Pruebas en `ProjectBillingHandlerTests`:
   - `AChargedMilestoneLeavesPendingAndCountsAsCharged`: con el Anticipo marcado, su `ChargeId`, `Charged` 4000000, `Paid` 0, `Pending` 8500000 y
     `Agreed` 12500000.
   - `AVoidedChargeCountsNowhereAndStaysInTheHistory`: `Charged` 0, `Pending` 8500000, el cobro en `Charges` con su motivo y el `ChargeId`
     apuntando a él.
   - `TheMilestonePointsToItsLatestCharge`: anulado y marcado de nuevo, `ChargeId` es el segundo, `Charges` trae los dos, el más nuevo primero, y
     `Charged` es 4000000.
   - `TheAllowedActionsFollowEachState`: sin cobros, la raíz da `ChargeMilestone`, `VoidMilestone` y `ChargeSupport`; con todo tocado, vacía. Un
     `Confirmed` da `Void`; el anulado más reciente, `Charge`; uno anulado que ya se reemplazó, vacío.
   - Las pruebas de la 631 cambian sólo el constructor y las acciones. En blanco sigue todo vacío y `Version` sigue en 0.

   Cambio: `ProjectBilling.cs` y `ProjectBillingDtos.cs`.

### Bloque C: las rutas (integración filtrada por nombre)

Pruebas en `ProjectChargesApiTests`, sobre un proyecto creado con `POST /from-quotation`.

8. **Marcar por HTTP (CA-1, CA-3, CA-4 y CA-5).**
   - `MarkingAMilestoneReturnsItsCharge`: con **sólo** `projects.billing.manage`, 201 con todos los campos del contrato; `invoice`, `payment`,
     `periodFrom`, `periodTo`, `voidReason` y `voidedAt` salen presentes y en `null`. El `Location` es el de `…/billing`. Hay una fila de
     auditoría y la versión del tablero no cambia. Deja `projects_charge_milestone_created.json`.
   - `TwoClicksAtOnceLeaveOneCharge`: dos peticiones con `Task.WhenAll` dan un 201 y un 409; `GET …/billing` trae un solo cobro y hay una sola fila
     de auditoría. Un tercer intento deja `projects_charge_milestone_already_charged.json`.
   - `DeliveryAndClosingMilestonesAreMarkedByHand`: con «Cierre» sembrado en `Closing`, marca la entrega y el cierre, y los dos dan 201. Deja
     `projects_charge_closing_milestone_created.json`.
   - `MarkingTheSupportReturnsItsCharge`: 201, y la segunda vez 409. Deja `projects_charge_support_created.json`.
   - `ChargingAndVoidingCreateNoOrder`: marcar, anular y volver a marcar dejan `quotations.orders` con cero filas de la empresa.
   - `AnUnknownMilestoneIs404`: deja `projects_charge_milestone_not_found.json`.
   - `WithoutBillingManageTheChargeRoutesAre403`: las cuatro rutas, con `projects.read`, `projects.manage` y `projects.work`.
   - `AnotherTenantInTheRouteIs403Never404`: las cuatro rutas, con `authorization.denied`. Deja `projects_charge_other_tenant_forbidden.json`.

   Cambio: las dos rutas de marcar. Las dos pruebas de accesos se completan en el paso 9 con las de anular.
9. **Anular por HTTP (CA-2 y CA-5).**
   - `VoidingAChargeKeepsItInTheHistory`: 200, versión 2 y una fila de auditoría. `GET …/billing` da `charged` 0 y `pending` 8500000, con el
     motivo en `charges[]`. Deja `projects_charge_voided.json` y `projects_billing_with_voided_charge.json`.
   - `AVoidedMilestoneIsMarkedAgain`: anula la Entrega de Descubrimiento, pendiente: 200, `pending` 7500000. La marca: 201 con otro número, `charged`
     5000000, y siguen los dos cobros. Deja `projects_milestone_voided.json` y `projects_billing_after_marking_again.json`.
   - `AnEmptyReasonIs422InReason`: en las dos rutas, `validation.failed` con `errors.reason`. Deja `projects_charge_void_reason_required.json`.
   - `AStaleVersionIs412AndAMissingOneIs428`: el cobro sigue `Confirmed`. Deja `projects_charge_void_stale_version.json` y
     `projects_charge_void_missing_if_match.json`.
   - `AnInvoicedPaidOrVoidedChargeCannotBeVoided`: con `status` puesto por SQL en `Invoiced` y en `Paid`, y con uno ya anulado y su versión al día:
     422 con su código. En `Paid`, `GET …/billing` da `charged` y `paid` en 4000000. Deja `projects_charge_void_invoiced.json`,
     `projects_charge_void_paid.json` y `projects_charge_void_already_voided.json`.
   - `AnUnknownChargeIs404`: también con el cobro de otro proyecto de la misma empresa. Deja `projects_charge_not_found.json`.

   Cambio: las dos rutas de anular. `ProjectBillingApiTests` ajusta la aserción de `allowedActions`.
10. **Documentación.** `README.md` y `.claude/rules/projects.md`. Sin prueba: no cambia comportamiento.

Al final de cada bloque se corren una vez las clases tocadas, y al final del C también `CompositionRootTests`, `ProjectsLayerTests` y
`TenantDeletionCoverageTests`.

Archivos de evidencia esperados, todos en `TestResults/evidencia` y según el contrato de `docs/evidencia.md` del plugin:

- De `MarkingAMilestoneReturnsItsCharge`: `projects_charge_milestone_created.json`.
- De `TwoClicksAtOnceLeaveOneCharge`: `projects_charge_milestone_already_charged.json`.
- De `DeliveryAndClosingMilestonesAreMarkedByHand`: `projects_charge_closing_milestone_created.json`.
- De `MarkingTheSupportReturnsItsCharge`: `projects_charge_support_created.json`.
- De `AnUnknownMilestoneIs404`: `projects_charge_milestone_not_found.json`.
- De `AnotherTenantInTheRouteIs403Never404`: `projects_charge_other_tenant_forbidden.json`.
- De `VoidingAChargeKeepsItInTheHistory`: `projects_charge_voided.json` y `projects_billing_with_voided_charge.json`.
- De `AVoidedMilestoneIsMarkedAgain`: `projects_milestone_voided.json` y `projects_billing_after_marking_again.json`.
- De `AnEmptyReasonIs422InReason`: `projects_charge_void_reason_required.json`.
- De `AStaleVersionIs412AndAMissingOneIs428`: `projects_charge_void_stale_version.json` y `projects_charge_void_missing_if_match.json`.
- De `AnInvoicedPaidOrVoidedChargeCannotBeVoided`: `projects_charge_void_invoiced.json`, `projects_charge_void_paid.json` y
  `projects_charge_void_already_voided.json`.
- De `AnUnknownChargeIs404`: `projects_charge_not_found.json`.

Cobertura: CA-1 en los pasos 2 y 8; CA-2 en 6, 7 y 9; CA-3 en 5 y 8; CA-4 en 8; CA-5 en 5, 6, 8 y 9.

## 7. Atajos prohibidos

- Comprobar si el hito ya tiene cobro antes de tomar el candado del consecutivo, o quitar los índices porque el candado «ya alcanza».
- Traducir el choque de índice en Application, o mirar sólo `23505` sin el nombre.
- Atrapar el 409 y reintentar, o devolver el cobro existente con 200.
- Numerar con `MAX(number) + 1` o con el conteo de filas.
- Auditar por `IAuditRecorder`, en otra transacción o después del commit.
- Borrar o reescribir un cobro anulado para volver a marcar el hito.
- Tomar los montos del cuerpo de la petición, de `ProjectPricing.Milestones` o recalcularlos.
- Duplicar en el handler de marcar la rama de proyecto en blanco que ya tiene el de leer.
- Subir la versión del proyecto, o mostrar cobros en el tablero.
- Llamar a Pedidos, POS o Facturación, o referenciar sus módulos.
- Agregar campos, rutas, permisos o códigos fuera del contrato, o columnas de factura, pago y período.
- Un `DROP`, `DELETE` o `UPDATE` en el `Up`.
- Relajar una prueba de arquitectura o de la 631 más allá de lo que dice el paso 7.
- Esperados calculados con el código bajo prueba: van los literales de la sección 6.
- Evidencia tomada a mano.
- Datos reales en una captura o un .json: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- Los nombres de los métodos privados, de las fábricas de `ProjectCharge` y de los métodos de los puertos.
- Cómo comparten código los dos comandos de marcar y el de anular un hito, que siguen el mismo orden.
- Si los comandos viven en un archivo o en dos, mientras cada uno quede en Application.
- La firma del parámetro nuevo de `ApproveWithBillingAsync`, sin cambiar lo que siembra hoy por defecto.
- La redacción exacta de los mensajes, los comentarios XML, el README y la regla.
- Unir pruebas de un mismo paso si comparten la siembra, sin perder ninguna afirmación ni archivo de evidencia.
