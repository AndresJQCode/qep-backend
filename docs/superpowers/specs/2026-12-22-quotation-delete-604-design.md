# Eliminar una cotización en borrador (`DELETE /quotations/{quotationId}`)

Tarjeta 604 (Trello, `[backend]`). Rebanada 1 de 3. Rama `feature/quotation-delete-604`, parte de `develop` `cf47cea69`.
Habilita la tarjeta frontend <https://trello.com/c/XGkVPmKH>.

Risk: medio. Una lectura que olvide el filtro muestra una cotización eliminada, y ningún compilador lo avisa. Lo mitigan la tabla de
lectores de § 2.5 y una prueba por cada lector que cambia.

## 1. Qué y por qué

Pedido de la tarjeta (contrato aprobado por el owner, 2026-12-21), literal:

> Permitir eliminar una cotización que nunca salió del borrador, con borrado lógico y auditoría, y avisar a Pipeline para que quite su
> vínculo con el negocio. Rebanada 1 de 3. Bajo `/api/v1/tenants/{tenantId}`.
>
> - `DELETE /quotations/{quotationId}` con permiso `quotations.quotation.manage` e `If-Match` (428 sin él, 412 con versión vieja, como las
>   demás escrituras de cotización). Responde 204.
> - Errores: 409 `quotations.quotation.not_deletable` si no es `Draft`, tiene `SentAt`, tiene pedido derivado o tiene plan de proyecto. 403
>   sin permiso o de otro tenant, nunca 404.
> - Efecto: borrado lógico (columna nueva de solo agregado; el `Up` de la migración NO borra datos ni pisa valores), auditoría atómica en
>   la misma transacción (IAuditRecorder) y evento `quotations.quotation.deleted.v1` a Pipeline, que quita el vínculo de la cotización con
>   el negocio. El contrato del payload es de los dos lados: publicador de Quotations, `QuotationEventPayloads` de Pipeline y
>   `QuotationEventPayloadsTests`. Outbox/inbox como los demás eventos de cotización.
> - No cambia: anular cotizaciones, las listas y lecturas existentes, que no muestran las eliminadas.
>
> Fuera: eliminar pedidos (rebanada 2) y unidades mínimas en 0 (rebanada 3). La pantalla es de otra tarjeta frontend.
> Términos: ninguno. Decisiones pendientes del owner: ninguna.

Criterios de aceptación, los mismos numerados para citarlos en § 6:

- **CA-1** `DELETE` con `quotations.quotation.manage` e `If-Match` vigente sobre un borrador que nunca salió responde 204.
- **CA-2** Sin `If-Match` responde 428; con versión vieja, 412. En los dos casos nada cambia.
- **CA-3** 409 `quotations.quotation.not_deletable` si no es `Draft`, tiene `SentAt`, tiene pedido derivado o tiene plan de proyecto.
- **CA-4** 403 sin el permiso o sobre la ruta de otro tenant, nunca 404.
- **CA-5** Borrado lógico en una columna nueva; el `Up` sólo agrega y no toca ninguna fila.
- **CA-6** La auditoría queda en la misma transacción que el borrado.
- **CA-7** `quotations.quotation.deleted.v1` sale por el outbox en esa misma transacción, y Pipeline quita el vínculo una sola vez. El
  payload está probado en los dos lados.
- **CA-8** Ninguna lista, lectura, exporte, informe ni búsqueda muestra o cuenta las eliminadas.
- **CA-9** Anular se comporta igual que hoy.

Prototipo: ninguno
Necesidad: https://trello.com/c/0hGXUt9w
Evidencia: API

## 2. Diseño

### 2.1 Piezas

| Pieza | Capa | Patrón del repo | Nombre |
| --- | --- | --- | --- |
| Ruta | `Modules.Quotations.Api` | minimal API del grupo `Quotations` | `MapDelete("/{quotationId:guid}", DeleteQuotationAsync)` |
| Caso de uso | `Modules.Quotations.Application` | CQ propio (`ICommand<bool>` y su handler) | `DeleteQuotationCommand`, `DeleteQuotationHandler` |
| Regla y mutación | `Modules.Quotations.Domain` | agregado con versión | `Quotation.DeletedAt`, `CanBeDeleted`, `Delete(MemberId, DateTimeOffset)` |
| Columna | `Modules.Quotations.Infrastructure` | migración aditiva | `quotations.quotations.deleted_at`, `AddQuotationDeletedAt` |
| Auditoría atómica | puerto en Application, adaptador en Infrastructure | recorder propio sobre `audit.entries` | `IQuotationAuditRecorder`, `QuotationAuditRecorder` |
| Evento | puerto existente y su adaptador | outbox transaccional | `IQuotationLifecycleEventPublisher.PublishDeleted` |
| Consumo | `Modules.Pipeline.*` | reclamo del outbox con inbox | `QuotationDeletedFact`, `TryReadQuotationDeleted`, `QuotationEventApplier.ApplyDeletedAsync` |

El permiso `quotations.quotation.manage` (`QuotationsPermissions.QuotationManage`) y su política ya existen: no se registra ninguno. El
handler sí se registra a mano en `QuotationsRegistration.cs`; si falta, compila y la ruta responde 500.

### 2.2 El caso de uso, en orden

1. El endpoint exige la política y lee `If-Match` con `QuotationsPreconditions.RequireVersion` (428).
2. `QuotationsAuthorization.EnsureAuthorized` revalida tenant y permiso (403), antes de tocar el repositorio.
3. `repository.FindAsync` y `QuotationNotFound.For` si no está en este tenant o ya fue eliminada (ver D-4).
4. `ProjectModuleGuard.EnsureAsync`: una de proyecto con `projects` apagado sigue siendo 403 `tenancy.module_not_enabled`.
5. `!quotation.CanBeDeleted`, o `IOrderRepository.FindByQuotationIdAsync` devuelve un pedido: `ResourceConflictException` con
   `quotations.quotation.not_deletable` (409).
6. `quotation.Version != ExpectedVersion`: `RequestConcurrencyException` `concurrency.conflict` (412). Va después del 409, como en
   `SaveQuotationHandler`: a quien tiene la pantalla vieja le sirve más saber que ya se envió.
7. `QuotationAdvisorResolver.ResolveAsync`, `quotation.Delete(member, now)`, `auditRecorder.Record(...)`,
   `lifecycleEvents.PublishDeleted(quotation, now)` y **un solo** `SaveChangesAsync`. El endpoint responde `Results.NoContent()`.

`CanBeDeleted` es `Status == Draft && SentAt is null && !HasProjectPlan && DeletedAt is null`. El pedido no lo ve el agregado y lo
pregunta el handler. `quotations.orders` es del mismo módulo (`orders.quotation_id`, índice único `IX_orders_quotation`), y el plan vive en
la propia fila (`project_plan`): **ninguna consulta cruza módulos**.

`Delete` escribe `DeletedAt`, `UpdatedBy`, `UpdatedAt` y sube `Version`. No cambia `Status` (sigue `Draft`), así que ningún lector de estados
ni ningún `ExportStatusLabels` conoce un valor nuevo. Si no se cumple `CanBeDeleted` lanza `InvalidOperationException`: es la red del
agregado, y el handler ya respondió 409.

**Carreras.** `Version` es token de concurrencia. Convertir, enviar, guardar o anular a la vez que se elimina deja un solo ganador y el otro
recibe 412 sin dejar auditoría ni evento.

### 2.3 Migración

`AddQuotationDeletedAt`: `ADD COLUMN deleted_at timestamp with time zone NULL` en `quotations.quotations`. Sin default, relleno, `UPDATE`,
`DROP` ni índice. El `Down` quita la columna.

- **Sin índice nuevo ni filtrado.** `IX_quotations_tenant_number` sigue sin filtro: el número de una eliminada queda gastado y no se
  reutiliza. `IX_quotations_tenant_external_key` tampoco cambia (ver § 2.5). El listado ya entra por tenant y fecha; `deleted_at IS NULL`
  sólo descarta unas pocas filas.
- **Es aditiva** (expand/contract): el código viejo no conoce la columna y la deja en `NULL`.
- **Mientras convivan pods viejos y nuevos**, uno viejo todavía muestra y deja editar una eliminada. Lo mismo pasa si se vuelve a una versión
  anterior: reaparecen como borradores. No se pierde ningún dato. El botón sale después, con la tarjeta frontend.
- Ningún `FromSql` lee la entidad `Quotation` (verificado por búsqueda), así que no hay lista de columnas que ampliar.

### 2.4 Evento y Pipeline

`quotations.quotation.deleted.v1`, correlación el id de la cotización, camelCase:

```json
{ "tenantId": "…", "quotationId": "…", "occurredAt": "…" }
```

No lleva número, cliente ni total: Pipeline sólo necesita saber cuál quitar.

Pipeline guarda el vínculo en dos sitios: la foto `pipeline.deal_quotations` (PK `(tenant_id, quotation_id)`, `deal_id` nullable) y
`pipeline.deals.primary_quotation_id`. `ApplyDeletedAsync`:

1. Sin el módulo `pipeline`, devuelve `false` y el mensaje queda procesado sin efecto, como los demás.
2. Sin foto, no hace nada (`true`). Esto también cubre el mensaje repetido.
3. Con foto enlazada: si la cotización era la principal, `deal.ClearPrimary(now)` (D27 del spec 2026-10-13: el monto queda manual con su
   último valor), y audita `pipeline.deal.quotation_unlinked`.
4. Quita la foto con `IDealQuotationRepository.Remove` (método nuevo). `Unlink` no basta: la foto quedaría suelta y
   `ListUnlinkedByCustomerAsync` la seguiría ofreciendo para enlazar.

El negocio no se borra, no cambia de etapa ni se reabre: el contrato sólo pide quitar el vínculo.

El evento se suma a la lista de `QuotationEventsProcessor`, con el mismo consumidor `pipeline.quotation-events`, reclamo, inbox y reintentos.
No hay worker ni singleton nuevo, así que `MultiReplicaInventory` no cambia. Pipeline no lleva migración.

### 2.5 Quién lee cotizaciones

Barrido hecho sobre `src/` por `.Quotations`, `QuotationsDbContext`, `IQuotationRepository` y SQL crudo con `quotations.quotations` o
`quotations.quotation_*`. El repositorio parte de una consulta privada única, `Live`
(`dbContext.Quotations.Where(q => q.DeletedAt == null)`).

**Excluyen las eliminadas (cambian):**

| Lector | Qué alimenta |
| --- | --- |
| `QuotationRepository.FindAsync`, `FindUntrackedAsync`, `FindHeaderAsync` | detalle, edición, líneas, envío, PDF, anulación, conversión, previews, Proyectos |
| `QuotationRepository.FilteredQuery` | lista, histórico del cliente, Excel (`ListForExportAsync`, `AnyForExportAsync`), herramientas del copiloto |
| `QuotationRepository.ListHistoryAsync` | historial: hoy un id que no existe da lista vacía, y una eliminada se ve igual |
| `QuotationRepository.FindIdsWithItemsAsync`, `FindIdsRequiringShippingAsync`, `FindNumbersAsync` | datos de las filas de las listas |
| `QuotationRepository.SearchProjectPlansAsync`, `ListApprovedProjectPlansAsync`, `FindByEstimationTaskAsync` | sólo las de plan, que no se eliminan; usan `Live` para que no haya una excepción que recordar |
| `DeletedVariantLineStore.ListDraftsWithVariantsAsync` | borradores que se reprecian al borrar una variante |
| `QuotationsTenantDataPurger.CountAsync` | conteo de la vista previa de eliminar empresa |
| `QuotationsReportSource.FilterQuotations` (Bootstrapper) | informe de cotizaciones y su resumen |
| `CatalogVariantUsageChecker.SalesLinesUsageSql` (Bootstrapper, SQL) | variante en uso |
| `CompanyUsageChecker.UsageSql` (Bootstrapper, SQL) | compañía en uso |
| `CustomerDeletionReferences.FindBlockersAsync` (Bootstrapper, SQL) | bloqueo de borrar cliente por cotizaciones |
| `CustomerMergeReferences.CountAsync` (Bootstrapper, SQL) | conteo de la vista previa de fusión |

**No cambian, y por qué:**

| Lector o escritor | Motivo |
| --- | --- |
| `QuotationRepository.FindByExternalKeyAsync` | Es idempotencia, no una lista. Si no viera la eliminada, el reintento de un agente de IA chocaría con `IX_quotations_tenant_external_key` y caería en `InvalidOperationException` (500). Devuelve la que creó y no la recrea |
| `CustomerMergeReferences.MoveAsync` | Escribe. Mueve también las eliminadas para que ninguna fila apunte a un cliente fusionado |
| `QuotationsTenantDataPurger.PurgeAsync` | Tiene que borrar todas las filas de la empresa |
| `QuotationUserReferenceProbe` | Es retención: la fila sigue guardando `advisor_id`, `created_by` y `updated_by` |
| `QuotationExpirationProcessor` | Sólo toma `Sent`; una eliminada es `Draft` |
| `CountProjectPlansByRoleAsync` | Sólo cuenta las de plan, que no se eliminan: el filtro sería código muerto |
| `OrdersReportSource` (número de la cotización del pedido) | Una cotización con pedido no se elimina |
| `DeletedVariantLineStore.BackfillProductSnapshotsAsync`, `PdfContentStore` | Mantenimiento de escritura; nada de eso se muestra |
| `QuotationRepository.FindPdfAsync` | Todo llamador carga antes la cotización por `FindAsync` |
| `ExportLoadSeeder` | Semilla de carga: sólo pregunta si ya sembró |
| `MarginReportSource`, `AiAgentSources` | Leen pedidos, no cotizaciones |
| Lectores de `pipeline.deal_quotations` | La foto ya no existe después del evento |

### 2.6 Discrepancias entre el contrato y el código

Ninguna cambia el contrato; cada una dice la lectura que se tomó.

- **D-1. Prefijo del código.** Los códigos de cotización empiezan por `quotation.` (`quotation.quotation.not_editable`); el contrato pide
  `quotations.quotation.not_deletable`. Se usa el del contrato, tal cual. Hay precedente del prefijo en `quotations.carrier.name_taken`.
- **D-2. `IAuditRecorder` no sirve literal en Quotations.** Su única implementación (`TenancyAuditRecorder`) acumula en `TenancyDbContext`, que
  `QuotationsUnitOfWork` no guarda: la entrada se perdería sin error. Se cumple lo que el contrato pide, auditoría atómica, como lo hacen
  Pipeline y Proyectos: un recorder propio que escribe `AuditEntry` por `QuotationsDbContext`, con la tabla excluida de sus migraciones.
  **Agrega una referencia nueva** de `Modules.Quotations.Infrastructure` a `Modules.Audit.Domain` y `Modules.Audit.Infrastructure`.
  `Modules.Quotations.Application` no referencia Audit, y `QuotationsLayerTests` no cambia. Se registra en el comentario de cierre.
  La acción es `quotation.quotation.deleted`, recurso `quotation`, origen `quotations`, los nombres que ya usa el módulo.
- **D-3. Plan de proyecto: 409 y no 422.** La regla del repo pide `ProjectPlanGuard.EnsureNone` en todo handler nuevo de `/quotations/{id}`,
  que da `422 quotation.project.plan_required`. El contrato pide 409 para ese caso, así que este handler **no** llama la guarda y lo cubre
  `CanBeDeleted`. La protección se conserva: el 409 no lleva ningún dato de la cotización. Se anota la excepción en la regla y en el README.
- **D-4. «Nunca 404».** Vale para el tenant: la ruta de otro tenant es 403 antes de leer. Un id que no está en el propio tenant (inexistente,
  ya eliminado o de otra empresa) responde `404 quotation.quotation.not_found`, igual para los tres, como todas las rutas por id del módulo.
  No confirma nada de otra empresa.
- **D-5. «Como las demás escrituras».** Hoy sólo `PUT /quotations/{id}` exige `If-Match`; anular, enviar y las líneas no. Se copia el
  contrato del `PUT`, y las otras no se tocan.
- **D-6. Hoy Pipeline casi nunca tendrá qué quitar.** La foto nace con `sent`, `converted` o `approved`, y lo eliminable nunca publicó
  ninguno. El consumo se implementa igual, porque el contrato lo pide, y las pruebas siembran la foto con un `sent.v1`.

**Consecuencias que el owner debe ver en «Code Review»:**

- Como una eliminada ya no bloquea borrar su cliente, su compañía o su variante, la fila oculta puede quedar con un id que ya no existe, y
  conserva los datos de las partes (nombre, documento, dirección) aunque el cliente se borre. Se van al eliminar la empresa.
- Un borrador cuyo WhatsApp salió pero no se pudo guardar (`quotation.send.unrecorded`) no tiene `SentAt`: el contrato lo deja eliminar.

### 2.7 Alternativas descartadas

- **Borrado físico (camino corto).** Contradice el contrato, y arrastra historial y PDF en cascada.
- **Un estado `Deleted` en `QuotationStatus`.** Un pod viejo falla al leer un valor que no conoce, y obliga a tocar etiquetas, filtros e
  informes. El contrato pide una columna.
- **`HasQueryFilter` global.** El repo no lo usa en ningún módulo: el patrón es `DeletedAt == null` explícito. No cubre el SQL crudo y
  escondería la fila a la idempotencia, a la purga y a la sonda de usuarios, que sí la necesitan.
- **Auditar por `IQuotationAuditPublisher` (camino corto).** Va al outbox y se proyecta después: el contrato pide el camino atómico.
- **Reutilizar el payload de `sent.v1`.** Obliga a Pipeline a exigir número y moneda para una operación que no los usa.
- **Que Quotations borre la foto de Pipeline por SQL.** Se salta el agregado del negocio y su auditoría.
- **`Unlink` en vez de quitar la foto.** La cotización eliminada seguiría ofreciéndose para enlazar.
- **Entrada en `quotation_history`.** Nadie la puede leer: el historial de una eliminada no se muestra. La auditoría dice quién y cuándo.

## 3. Código a imitar

| Pieza nueva | Archivo que ya hace lo mismo |
| --- | --- |
| Endpoint `DELETE` con `If-Match` y 204 | `src/Modules/Catalog/Modules.Catalog.Api/PriceListEndpoints.cs` (`DeleteAsync`); el 428, `SaveQuotationAsync` en `src/Modules/Quotations/Modules.Quotations.Api/QuotationEndpoints.cs` |
| Comando y handler | `src/Modules/Purchases/Modules.Purchases.Application/DeletePurchaseOrder.cs`; el orden de guardas, `src/Modules/Quotations/Modules.Quotations.Application/SaveQuotation.cs` |
| 409 desde Application | `src/Modules/Quotations/Modules.Quotations.Application/CancelOrder.cs` (`ResourceConflictException`) |
| Mutación con versión | `Quotation.Void` en `src/Modules/Quotations/Modules.Quotations.Domain/Quotation.cs` |
| `DeletedAt` y su filtro explícito | `src/Modules/Geography/Modules.Geography.Infrastructure/Persistence/CitySynonymRepository.cs` |
| Migración de una columna nullable | `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/Migrations/20261215192016_AddProjectQuotationApproval.cs` |
| Recorder atómico | `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Persistence/PipelineAuditRecorder.cs`; el mapeo, `src/Modules/Projects/Modules.Projects.Infrastructure/Persistence/ProjectsDbContext.cs` (`ConfigureEntry(ownsTable: false)`) |
| Publicación del evento | `PublishSent` en `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/QuotationLifecycleEventPublisher.cs` |
| Lectura del payload | `TryReadOrderCancelled` en `src/Modules/Pipeline/Modules.Pipeline.Infrastructure/Messaging/QuotationEventPayloads.cs` |
| Aplicador | paso 2 de `ApplyQuotationAsync` en `src/Modules/Pipeline/Modules.Pipeline.Application/QuotationEvents.cs` |
| Prueba de API con evidencia | `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationPlanApiTests.cs` (`SendAsync`) y `tests/Shared/ApiEvidence.cs` |
| Prueba de migración aditiva | `TheApprovalMigrationOnlyAddsANullableColumn` en `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/ProjectQuotationsMigrationTests.cs` |
| Prueba del worker | `tests/Modules/Pipeline/Modules.Pipeline.IntegrationTests/QuotationEventsWorkerTests.cs` |

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD con RED y GREEN literales; el `Up` nunca borra datos; doble capa de aislamiento de tenant (403); ningún status HTTP a
  mano en un handler; auditoría y outbox en la misma transacción; textos en español tuteando; rutas absolutas del worktree.
- `.claude/rules/quotations-pos-catalog.md`: el payload es contrato con Pipeline y se cambia en los dos lados; `ProjectPlanGuard` en cada
  handler por id (excepción D-3); un lector nuevo de la lista filtra en `FilteredQuery`; un `FromSql` lista todas las columnas.
- `.claude/rules/sql-entre-modulos.md`: `CatalogVariantUsageChecker`, `CompanyUsageChecker`, `CustomerDeletionReferences` y
  `CustomerMergeReferences` leen `quotations.quotations` por nombre. Desde esta tarjeta leen también `deleted_at`: las réplicas a mano de
  sus pruebas la declaran, y la gemela contra el esquema migrado sigue en verde.
- `.claude/rules/build-y-despliegue.md`: migración expand/contract, generada con el factory de diseño; los `packages.lock.json` se regeneran
  con `dotnet restore --force-evaluate` y van en el mismo commit que la referencia nueva.
- `.claude/rules/pipeline.md`: `Approved` y `Converted` son terminales para `sent`; el aplicador no guarda.
- `.claude/rules/tenancy-y-servicios.md`: sin tabla nueva, el purgador y `TenantDeletionCoverageTests` no cambian de lista.
- `.claude/rules/companies.md` y `.claude/rules/customers.md`: el borrado toma el candado y vuelve a consultar; aquí sólo cambia qué cuenta
  la consulta.
- `docs/glosario.md`: ningún término nuevo.

## 5. Archivos

Rutas relativas a la raíz del worktree. `Q` = `src/Modules/Quotations/Modules.Quotations`, `P` = `src/Modules/Pipeline/Modules.Pipeline`.

**Crear**

- `Q.Application/DeleteQuotation.cs`: comando, handler y la constante `quotations.quotation.not_deletable`.
- `Q.Application/IQuotationAuditRecorder.cs`: puerto de la auditoría atómica del módulo.
- `Q.Infrastructure/Persistence/QuotationAuditRecorder.cs`: escribe `AuditEntry` en `QuotationsDbContext`.
- `Q.Infrastructure/Persistence/Migrations/<fecha>_AddQuotationDeletedAt.cs` y su `.Designer.cs`: la columna.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/DeleteQuotationHandlerTests.cs`: orden de guardas, 409, auditoría y evento.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationDeleteApiTests.cs`: contrato HTTP, efecto, lecturas y evidencia.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationDeletedAtMigrationTests.cs`: el `Up` sólo agrega.

**Modificar en Quotations**

- `Q.Domain/Quotation.cs`: `DeletedAt`, `CanBeDeleted`, `Delete`.
- `Q.Api/QuotationEndpoints.cs`: la ruta y sus `ProducesProblem` (403, 404, 409, 412, 428).
- `Q.Application/IQuotationLifecycleEventPublisher.cs`: `PublishDeleted`.
- `Q.Application/IQuotationRepository.cs`: documenta que todo excluye las eliminadas, salvo `FindByExternalKeyAsync`.
- `Q.Infrastructure/Persistence/QuotationLifecycleEventPublisher.cs`: nombre del evento y su payload.
- `Q.Infrastructure/Persistence/QuotationsDbContext.cs`: mapeo de `deleted_at` y proyección de `audit.entries`.
- `Q.Infrastructure/Persistence/Migrations/QuotationsDbContextModelSnapshot.cs`: generado.
- `Q.Infrastructure/Persistence/QuotationRepository.cs`: consulta `Live`.
- `Q.Infrastructure/Persistence/DeletedVariantLineStore.cs`: deja fuera los borradores eliminados.
- `Q.Infrastructure/Persistence/QuotationsTenantDataPurger.cs`: el conteo los deja fuera; la purga no cambia.
- `Q.Infrastructure/QuotationsInfrastructureExtensions.cs`: registra el recorder.
- `Q.Infrastructure/Modules.Quotations.Infrastructure.csproj`: referencias a `Modules.Audit.Domain` y `Modules.Audit.Infrastructure`.
- Los `packages.lock.json` que cambie `dotnet restore --force-evaluate`.

**Modificar en Pipeline**

- `P.Application/QuotationEvents.cs`: `QuotationDeletedFact` y `ApplyDeletedAsync`.
- `P.Application/PipelinePorts.cs`: `IDealQuotationRepository.Remove`.
- `P.Infrastructure/Persistence/PipelineRepositories.cs`: su implementación.
- `P.Infrastructure/Messaging/QuotationEventPayloads.cs`: `TryReadQuotationDeleted`.
- `P.Infrastructure/Messaging/QuotationEventsProcessor.cs`: el evento en la lista y en el `switch`.

**Modificar en Bootstrapper**

- `src/Bootstrapper/Registration/QuotationsRegistration.cs`: registra el handler.
- `src/Bootstrapper/QuotationsReportSource.cs`, `CatalogVariantUsageChecker.cs`, `CompanyUsageChecker.cs`, `CustomerDeletionReferences.cs`
  y `CustomerMergeReferences.cs` (sólo `CountAsync`): `deleted_at IS NULL`.

**Modificar en pruebas**

- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationTests.cs`: reglas de `CanBeDeleted` y `Delete`.
- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsTestDoubles.cs`: `PublishDeleted` y un doble del recorder.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/`: `DeletedVariantLineStoreTests.cs`, `QuotationsTenantDataPurgerTests.cs` y
  `ExternalQuotationServiceTests.cs`, un caso cada una.
- `tests/Modules/Pipeline/Modules.Pipeline.UnitTests/`: `QuotationEventPayloadsTests.cs`, `QuotationEventApplierTests.cs` y
  `PipelineFakes.cs` (`Remove`).
- `tests/Modules/Pipeline/Modules.Pipeline.IntegrationTests/QuotationEventsWorkerTests.cs`: el evento por el worker.
- `tests/Modules/Reporting/Modules.Reporting.IntegrationTests/QuotationsReportApiTests.cs`: lista y resumen.
- `tests/Bootstrapper/Bootstrapper.UnitTests/`: `CatalogVariantUsageCheckerTests.cs`, `CompanyUsageCheckerTests.cs` y
  `CustomerMergeReferencesTests.cs`: `deleted_at` en la réplica y un caso cada una.
- `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerDeletionAcrossModulesTests.cs`: una eliminada no bloquea.

**Modificar en documentación**

- `docs/integracion-cotizaciones-y-pedidos.md`: la ruta y el código de error.
- `README.md`: el evento y su payload en «Eventos de Quotations», y la excepción de D-3 en «Las rutas de noviembre no ven estas cotizaciones».
- `.claude/rules/quotations-pos-catalog.md`: el evento, la excepción D-3 y la regla «un lector nuevo excluye `deleted_at`».
- `.claude/rules/sql-entre-modulos.md`: `deleted_at` en los cuatro lectores.

`docs/estado.md` no se toca en la rama: se actualiza en `develop`, al mergear.

## 6. Pasos

Tres bloques, un implementador por bloque, un commit por paso. RED antes que GREEN, con la salida literal de los dos. Si el fallo esperado es
de compilación, el RED es el build y no levanta contenedores. La integración se filtra por nombre de prueba.

### Bloque A: eliminar (Quotations)

1. **Dominio** (CA-3, CA-5). Primero, en `QuotationTests`:
   - `ADraftThatNeverLeftCanBeDeleted`: tras `Delete`, `DeletedAt` y `UpdatedBy` quedan puestos, `Version` sube en uno y `Status` sigue `Draft`.
   - `AQuotationThatLeftTheDraftCannotBeDeleted`: `CanBeDeleted` es `false` para `Sent`, `Voided`, `Expired` y `Converted`, para un `Draft` con
     plan y para una ya eliminada; `Delete` lanza y no cambia nada.

   Cambio: `DeletedAt`, `CanBeDeleted` y `Delete`.
2. **Migración** (CA-5). Primero, `QuotationDeletedAtMigrationTests.TheDeletedAtMigrationOnlyAddsANullableColumn`: siembra dos cotizaciones con el
   esquema anterior, migra y afirma que las filas son idénticas, que `deleted_at` es `NULL` en las dos y que la columna es
   `timestamp with time zone` y nullable. Cambio: el mapeo y la migración:

   ```powershell
   dotnet ef migrations add AddQuotationDeletedAt --project src/Modules/Quotations/Modules.Quotations.Infrastructure --context QuotationsDbContext -o Persistence/Migrations
   ```

   Se lee el `Up` generado: un solo `AddColumn`.
3. **Auditoría atómica, evento y handler** (CA-3, CA-6, CA-7). Primero, en `DeleteQuotationHandlerTests`:
   - `DeletingADraftRecordsTheAuditAndPublishesTheEvent`: un guardado, una entrada `quotation.quotation.deleted` con el actor y un evento de esa
     cotización.
   - `ADraftWithAnOrderIsNotDeletable`: con un pedido en el repositorio, 409 `quotations.quotation.not_deletable`, sin guardar, auditar ni publicar.
   - `AStaleVersionIsAConcurrencyConflict`: `concurrency.conflict`, sin guardar.
   - `ASentQuotationWithAStaleVersionIsNotDeletable`: gana el 409 sobre el 412.

   Cambio: comando, handler, `IQuotationAuditRecorder` y su adaptador, la proyección de `audit.entries`, las referencias con sus lock files,
   `PublishDeleted` y los registros. Después de mapear `audit.entries`, `dotnet ef migrations has-pending-model-changes` no debe pedir otra
   migración; si la pide, se regenera la del paso 2 y se revisa que no cree `audit.entries`.
4. **Endpoint** (CA-1 a CA-7, CA-9). Primero, en `QuotationDeleteApiTests`, sólo con datos sembrados por el harness:

   | Prueba | Qué afirma | Evidencia que deja |
   | --- | --- | --- |
   | `DeletingADraftAnswersNoContent` | 204 sin cuerpo; el `GET` siguiente da 404 | `Quotations_delete_borrador_204.json` |
   | `DeletingWithoutIfMatchIsPreconditionRequired` | 428; el `GET` sigue en 200 con la misma versión | `Quotations_delete_sin_if_match_428.json` |
   | `DeletingWithAStaleVersionIsAConflict` | tras editarla, 412 `concurrency.conflict`; sigue existiendo | `Quotations_delete_version_vieja_412.json` |
   | `DeletingASentQuotationIsNotDeletable` | 409 `quotations.quotation.not_deletable`; sigue `Sent` | `Quotations_delete_enviada_409.json` |
   | `DeletingAQuotationWithAProjectPlanIsNotDeletable` | con `projects` prendido, el mismo 409 y ningún precio en el cuerpo | `Quotations_delete_plan_proyecto_409.json` |
   | `DeletingADraftWithSentAtIsNotDeletable` | `Draft` con `sent_at` puesto por SQL: el mismo 409 | ninguna |
   | `DeletingADraftWithAnOrderIsNotDeletable` | convertida y devuelta a `Draft` sin `sent_at` por SQL: el mismo 409 | ninguna |
   | `DeletingThroughAnotherTenantIsForbidden` | 403 `authorization.denied`; el dueño la sigue viendo | `Quotations_delete_otro_tenant_403.json` |
   | `DeletingWithoutTheManagePermissionIsForbidden` | sólo con `quotations.quotation.read`, 403 | ninguna |
   | `DeletingTwiceIsNotFound` | la segunda da 404 `quotation.quotation.not_found` y no deja otra auditoría ni otro evento | ninguna |
   | `DeletingWritesTheAuditEntryAndTheDeletedEvent` | sin correr workers, una fila en `audit.entries` con el actor y un `deleted.v1` con `tenantId`, `quotationId` y `occurredAt` | ninguna |
   | `ADeleteWhoseSaveFailsLeavesNothing` | con un guardado que falla: cotización visible, sin auditoría y sin evento | ninguna |
   | `VoidingADraftStaysAsItWas` | `POST /void` sin `If-Match` sigue en 200 `Voided`, y la anulada sigue en la lista | ninguna |

   `Quotations_delete_*.json` los escribe `ApiEvidence.WriteAsync` en `TestResults/evidencia`, por el camino de
   `ProjectQuotationPlanApiTests.SendAsync(..., evidence:, ifMatch:)`. `ADeleteWhoseSaveFailsLeavesNothing` usa un préstamo propio y el interceptor
   de fallas de `ASendWhoseSaveFailsLeavesNoEventAndTheQuotationInDraft`. Cambio: la ruta y `DeleteQuotationAsync`.

### Bloque B: nadie muestra las eliminadas (CA-8)

5. **Lecturas del módulo.** Primero, en `QuotationDeleteApiTests`:
   - `ADeletedQuotationLeavesTheListTheHistoryAndTheExport`: con una viva y una eliminada del mismo cliente, la lista y sus filtros por cliente y
     por número traen sólo la viva, con `total` 1; el historial de la eliminada sale vacío; el Excel trae una fila.
   - `NoRouteByIdAnswersForADeletedQuotation`: teoría sobre guardar, preview, cambiar cliente, agregar línea, enviar, marcar enviada, PDF, anular
     y convertir. Todas dan 404 `quotation.quotation.not_found`.
   - `ExportingOnlyDeletedQuotationsHasNothingToExport`: el 422 de «sin filas» de hoy, y no encola nada.

   Y un caso en cada prueba existente:
   - `ExternalQuotationServiceTests.TheSameExternalKeyReturnsADeletedQuotationWithoutRecreatingIt`: `AlreadyExisted` con el mismo id y ninguna fila
     nueva. Protege la excepción de § 2.5: pasa antes de filtrar y se rompe si alguien filtra también esa consulta.
   - `DeletedVariantLineStoreTests.ListDraftsLeavesOutDeletedDrafts`.
   - `QuotationsTenantDataPurgerTests.TheCountLeavesOutDeletedQuotationsAndThePurgeRemovesThem`.

   Cambio: `Live` en el repositorio, `DeletedVariantLineStore` y `CountAsync` del purgador.
6. **Lecturas de Bootstrapper.** Primero:
   - `QuotationsReportApiTests.ADeletedQuotationIsNotReported`: ni en la lista ni en el total del resumen.
   - `CatalogVariantUsageCheckerTests.ALineOfADeletedQuotationDoesNotCountAsUse`.
   - `CompanyUsageCheckerTests.ADeletedQuotationDoesNotMakeTheCompanyUsed`.
   - `CustomerDeletionAcrossModulesTests.ADeletedQuotationDoesNotBlockTheDeletion`: con otra viva del mismo cliente sí bloquea.
   - `CustomerMergeReferencesTests.DeletedQuotationsMoveButAreNotCounted`.

   Cambio: `deleted_at IS NULL` en los cinco lectores. Después corren las gemelas contra el esquema migrado:
   `CompanyDeletionApiTests.TheRealUsageCheckerRunsAgainstTheMigratedSchema`,
   `CustomerMergeAcrossModulesApiTests.TheRealAdapterRunsAgainstTheMigratedSchema` y
   `VariantLinesMigrationTests.TheCatalogUsageQueryFindsTheBackfilledVariant`.

### Bloque C: Pipeline quita el vínculo (CA-7)

7. **Payload.** Primero, en `QuotationEventPayloadsTests`:
   - `ADeletedPayloadIsReadByName`: con el mismo JSON que afirma `DeletingWritesTheAuditEntryAndTheDeletedEvent` del otro lado.
   - `ABrokenPayloadIsNotRead`: se amplía a `TryReadQuotationDeleted`.

   Cambio: `QuotationDeletedFact` y `TryReadQuotationDeleted`.
8. **Aplicador.** Primero, en `QuotationEventApplierTests`, sembrando la foto con `ApplySentAsync`:
   - `ADeletedPrimaryQuotationLeavesItsDealWithoutIt`: sin principal, con el mismo monto y la misma etapa, sin foto y con una auditoría
     `quotation_unlinked`.
   - `ADeletedSecondaryQuotationKeepsThePrimary`.
   - `ARepeatedDeletionChangesNothing` y `ADeletionWithoutASnapshotDoesNothing`.
   - `ADeletionInATenantWithoutPipelineHasNoEffect`: devuelve `false`.

   Cambio: `ApplyDeletedAsync` y `Remove`.
9. **Worker.** Primero, en `QuotationEventsWorkerTests`, `ADeletedQuotationLeavesItsDealThroughTheWorker`: un `sent.v1` y un `deleted.v1` por el
   outbox; el detalle del negocio no la lista ni la tiene de principal, y drenar otra vez no cambia nada. Cambio: el evento en
   `QuotationEventsProcessor`.
10. **Documentación** (sin prueba): los cuatro archivos de § 5, en un commit `docs:`.

**Criterios y pasos:** CA-1: 4. CA-2: 3 y 4. CA-3: 1, 3 y 4. CA-4: 4. CA-5: 1 y 2. CA-6: 3 y 4. CA-7: 3, 4, 7, 8 y 9. CA-8: 5 y 6. CA-9: 4.

**Cierre.** El implementador termina con `.\scripts\test-feature.ps1 -DryRun`. El gate lo corre la sesión que cierra la rama; su aviso por la
referencia nueva a Audit (D-2) se nombra en el comentario de cierre, y no frena el merge. Antes del merge se le informa al owner la revisión del
`Up`.

## 7. Atajos prohibidos

- Borrar la fila con `Remove` o `DELETE` en vez de marcar `deleted_at`.
- Inyectar `IAuditRecorder` de Tenancy: compila y la entrada se pierde. Tampoco cambiarlo por el publicador de outbox sin decirlo (D-2).
- Escribir a mano el SQL de `audit.entries`, o copiar el recorder en el handler.
- Armar el 409 en el endpoint, o cambiar `ApiExceptionHandler` para este código.
- Lanzar `QuotationsDomainException` para lo no eliminable: sale 422 y el contrato pide 409.
- Filtrar las eliminadas en memoria, en el endpoint o en el DTO, en vez de en la consulta.
- Dejar un lector de § 2.5 sin filtro porque «casi nunca pasa», o filtrar también uno de los que no cambian.
- Un `HasQueryFilter` con `IgnoreQueryFilters` por todo el repo.
- Que Quotations toque tablas de Pipeline, o que Pipeline lea `quotations.quotations` para saber si existe.
- Agregar el evento sólo en un lado, o probarlo sólo en uno.
- Tragar el payload roto con un `catch` nuevo: `QuotationEventPayloads` ya tiene su forma de decir «inválido».
- Commitear el `.csproj` sin los lock files: en local pasa y el `docker build` cae con `NU1004`.
- Un índice o un `UPDATE` en la migración «de paso».
- Una prueba que calcule el valor esperado como lo calcula el código, o que afirme cuántas veces se llamó a algo interno.
- Evidencia tomada a mano: los `.json` los escriben las pruebas.
- Datos reales en una captura o un `.json`: sólo datos de seed.

## 8. Lo que queda al criterio del implementador

- El texto de los mensajes de las excepciones, en el idioma de sus vecinas y sin datos de la cotización.
- El nombre de `Live` y de los métodos privados, y si `CanBeDeleted` se parte en condiciones.
- La firma exacta de `IQuotationAuditRecorder.Record`, mientras el actor, la acción, el recurso y el instante sean los de D-2.
- Cómo se siembran por SQL los dos estados que el dominio no produce (`Draft` con `sent_at`, `Draft` con pedido).
- Repartir `QuotationDeleteApiTests` en dos clases si crece, conservando los nombres de las pruebas y de los archivos de evidencia.
- Si una prueba nombrada ya cubre a otra, fundirlas, siempre que cada criterio y cada lector que cambia conserve la suya.

No queda a su criterio: el contrato HTTP, el payload, las dos listas de § 2.5 ni las discrepancias de § 2.6. Si algo de eso no calza al
implementar, se para y se informa.
