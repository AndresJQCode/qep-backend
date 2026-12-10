# Plan — WMS: reubicación de placas con motor de reglas (Warehouse Studio, rebanada 7)

Spec: `docs/superpowers/specs/2026-12-07-wms-reubicacion-reglas-design.md`. Tarjeta: <https://trello.com/c/U1uPkBT2>. Rama
`feature/wms-reubicacion-reglas` (worktree `../qep-backend-worktrees/wms-reubicacion-reglas`), desde `develop` `9f1bec1c6`.

Reglas (CLAUDE.md, «Ejecución de planes: por bloques»): tres bloques, **un implementador por bloque**, un commit por tarea (conventional
commits en inglés, con las líneas `Session:` y `Co-Authored-By:` que pase quien lanza), una revisión por bloque y la revisión fuerte de la
rama al final. TDD: RED antes que GREEN con la salida literal (la del build cuando el RED es de compilación). El implementador corre sólo
los filtros de abajo, **nunca** el gate ni la suite: `.\scripts\test-feature.ps1` lo corre quien cierra la rama. El `Up` de la migración
nunca borra datos. `docs/estado.md` y su registro los toca quien mergea, en `develop`.

**Rutas absolutas siempre** (el cwd de un subagente es el checkout principal): todo archivo va bajo
`/Users/andresjaramillo/datos/repositories/qep/qep-backend-worktrees/wms-reubicacion-reglas/`. Tras cada tarea, `git status --short`
también en el checkout principal, que debe seguir limpio.

Filtros:

```
dotnet test tests/Modules/Wms/Modules.Wms.UnitTests --filter "FullyQualifiedName~Relocation|FullyQualifiedName~IntelligenceSummary"
dotnet test tests/Modules/Wms/Modules.Wms.IntegrationTests --filter "FullyQualifiedName~Relocation|FullyQualifiedName~IntelligenceSummary"
```

Un build sin pipe (`dotnet build src/Api`), o con `${PIPESTATUS[0]}`: un `| tail` siempre da 0.

**Convivencia con la rebanada 6** (`feature/wms-diagnostico-simulacion`, en paralelo, spec §3.8): no se crean permisos (ya existen), no se
toca `CompositionRootTests` ni `WmsLayerTests`, no se refactoriza `IWarehouseLayoutReadStore`, `LayoutBinProjector` ni nada compartido
(se usan tal cual), las distancias viven en `RelocationGeometry.cs`, los códigos en `RelocationErrorCodes.cs` y la auditoría en
`RelocationAudit`. Archivos compartidos: sólo una línea o un bloque en `WmsDbContext.cs`, `WmsInfrastructureExtensions.cs`,
`WmsEndpoints.cs` (al final de la lista), `QepServiceCollectionExtensions.cs` (después de los handlers del plano) y
`WmsUserReferenceProbe.cs`.

## Bloque 1 — Dominio y motor puro (sin base)

Todo puro y con pruebas unitarias en `tests/Modules/Wms/Modules.Wms.UnitTests/Warehousing/`. Al final del bloque el motor calcula una
propuesta completa a partir de una foto en memoria.

1. **Entidad y códigos.** RED de `RelocationProposalTests` (spec §10.1). Archivos:
   `src/Modules/Wms/Modules.Wms.Domain/Warehousing/RelocationProposal.cs` (entidad, `RelocationMove`, enums, `RelocationRules`,
   `RelocationMoveLine`, `RelocationMetrics`, `Lifetime = 24 h`; §3.4) y `.../Warehousing/RelocationErrorCodes.cs` (los seis códigos de
   §5.1). Commit `feat(wms): relocation proposal and its states`.
2. **DTOs, requests y puertos.** `src/Modules/Wms/Modules.Wms.Application/Warehousing/Relocation/RelocationDtos.cs` (§4.1 a §4.3, con el
   motivo BFF en cada DTO) y `RelocationPorts.cs` (`IRelocationProposalRepository`, `IRelocationReadStore`, sus records y `RelocationAudit`;
   §3.5). Con el validador: RED de `CreateRelocationProposalValidatorTests`; `CreateRelocationProposal.cs` sólo con
   `CreateRelocationProposalCommand`, `From(request)` y `CreateRelocationProposalValidator` (el handler llega en el bloque 3). Commit
   `feat(wms): relocation proposal contract and validator`.
3. **Foto y geometría.** `RelocationSnapshot.cs` (records de la foto en memoria: hojas candidatas con distancia, nivel cómodo, pasillo,
   rasgos; contenidos; líneas abiertas; plano y versión) y `RelocationGeometry.cs` (§6.2 y §6.3: `CenterOf`, punto de la hoja, origen con su
   respaldo, distancia, niveles cómodos, `ComfortMaxBaseHeightM`). RED de `RelocationGeometryTests`. La construcción de la foto desde los
   puertos (`RelocationSnapshotLoader`) llega en el bloque 2. Commit `feat(wms): relocation geometry, travel and comfort levels`.
4. **Rotación y ABC.** `RelocationAbc.cs` (§6.4: ventana, días efectivos, clase con `productsByClass` o 80/95, alcance). RED de
   `RelocationAbcTests`. Commit `feat(wms): pick-line rotation and ABC classes for relocation`.
5. **Reglas que siempre se cumplen.** `RelocationChecks.cs` (§6.6: `CheckSource`, `CheckTarget`, orden de los códigos; misma comparación
   de clases que `PutawayRanker`, sin tocarlo). RED de `RelocationChecksTests`. Commit `feat(wms): relocation hard rules`.
6. **Motor y métricas.** `RelocationPlanner.cs` (§6.7) y `RelocationMetricsCalculator.cs` (§6.8 y §6.9). RED de `RelocationPlannerTests`
   (incluye `ShuffledInputGivesTheSameMoves` y los dos de `rules`) y `RelocationMetricsCalculatorTests`. Commit
   `feat(wms): rules engine and before-after metrics for relocation`.

Revisión del bloque: determinismo (ningún `DateTime.Now`, `Random`, `HashSet` iterado sin ordenar ni orden de entrada como desempate),
las fórmulas contra §6, y que nada de Application referencie EF o Npgsql.

## Bloque 2 — Persistencia, lecturas y migración

Integración con Postgres en `tests/Modules/Wms/Modules.Wms.IntegrationTests/`, filtrada por nombre.

7. **Mapeo y repositorio.** `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/RelocationProposalModel.cs` (§7.1, patrón
   `OperatingProfileModel`/`WarehouseTaskModel`), `RelocationProposalRepository.cs`; en `WmsDbContext.cs` el `DbSet` y la llamada a
   `Configure`; registros en `src/Modules/Wms/Modules.Wms.Infrastructure/WmsInfrastructureExtensions.cs`. Prueba de mapeo junto a
   `WmsDbContextMappingTests` si hace falta. Commit `feat(wms): relocation proposals mapping and repository`.
8. **Migración.** `dotnet ef migrations add AddRelocationProposals --project src/Modules/Wms/Modules.Wms.Infrastructure --context
   WmsDbContext -o Persistence/Migrations`; agregar a mano `FK_relocation_proposals_warehouse` (`RESTRICT`) en `Up` y su borrado en `Down`.
   RED → GREEN de `RelocationMigrationTests`. **Revisar el `Up` contra §8** (sólo `CREATE`/`ADD CONSTRAINT` sobre tablas nuevas) y dejar el
   resultado para el comentario de cierre. Si `develop` ya trae otra migración de Wms: borrar ésta, traer `develop`, generarla encima.
   Commit `feat(wms): AddRelocationProposals migration`.
9. **Lector de la bodega.** `RelocationReadStore.cs` (§7.2; confirmar cada columna contra el modelo). RED → GREEN de
   `RelocationReadStoreTests` (`TheReadStoreReadsTheMigratedSchema`, `PickLinesCountDistinctTaskLinesAndSkipHandlingAndReversals`).
   Commit `feat(wms): relocation read store`.
10. **Cargador de la foto.** `src/Modules/Wms/Modules.Wms.Application/Warehousing/Relocation/RelocationSnapshotLoader.cs` (§6.1: plano con
    `no_layout`, `LayoutBinProjector.Project` sin cambios, los cinco métodos del lector, perfil activo opcional), registrado en
    `WmsInfrastructureExtensions.cs`. Su prueba va con las de API del bloque 3; aquí basta el build. Commit
    `feat(wms): relocation snapshot loader`.
11. **Sonda de usuarios.** `WmsUserReferenceProbe.cs` (`created_by`, `resolved_by`) y `AProposalCreatedOrResolvedByTheUserRetainsIt` en el
    archivo de pruebas de la sonda. Commit `feat(wms): user retention probe counts relocation proposals`.

Revisión del bloque: `Up` sin borrar, SQL una consulta por conjunto y por tenant y bodega, ninguna escritura sobre `stock_movements`.

## Bloque 3 — Casos de uso, rutas y cierre

12. **Resumen.** `GetIntelligenceSummary.cs` (§6.9), `RelocationEndpoints.cs` con la ruta `GET …/intelligence/summary`
    (`wms.intelligence.read`), `RelocationEndpoints.Map(group);` al final de `WmsEndpoints.cs`, handler en
    `src/Bootstrapper/QepServiceCollectionExtensions.cs` (bloque «Spec 2026-12-07 (reubicación de placas)» después de los del plano). RED →
    GREEN de `IntelligenceSummaryApiTests`. Commit `feat(wms): intelligence summary endpoint`.
13. **Calcular y leer.** Handler de `CreateRelocationProposal.cs` (§6.12), `GetRelocationProposal.cs` (estado efectivo, §6.10),
    `RelocationComposer.cs` (nombres de `IWmsCatalogReader.GetVariantsAsync`, códigos de ubicación), rutas `POST …/relocation-proposals`
    (`RequireIdempotencyKey()`, 201 + `Location`) y `GET …/{id}`. RED → GREEN de: criterios 1, 2 y 3, `no_layout`, `no_active_profile`,
    validación, 404/403, 428/409 de la clave, `AReaderCanGetButNotCalculate`, `FiveThousandBinsAnswerWithoutAQueryPerBin`. Commit
    `feat(wms): calculate and read relocation proposals`.
14. **Aprobar.** `ApproveRelocationProposal.cs` (§6.11 en ese orden: candado `relocation-proposal:{id:N}` antes de cargar, revalidación,
    `MarkStale` + 409, alcance por dueño, `task-seq` y relectura de líneas abiertas, `WarehouseTask.CreateMove` por movimiento válido,
    auditorías, recibo antes de guardar), ruta con `.RequireAuthorization(WmsPermissions.IntelligenceManage, WmsPermissions.TaskManage)` y
    `RequireIdempotencyKey()`. RED → GREEN de los criterios 4, 5 y 6, `ApproveNeedsBothPermissions`, `TwoApprovalsAtOnceCreateTheTasksOnce`,
    `AMoveTaskFromAProposalRunsLikeAnyMove`. Commit `feat(wms): approve a relocation proposal into move tasks`.
15. **Descartar.** `DiscardRelocationProposal.cs` (§6.12) y su ruta. RED → GREEN de las dos pruebas de descarte. Commit
    `feat(wms): discard relocation proposals`.
16. **Cierre.** Regla nueva en `.claude/rules/wms.md` (la unidad que se reubica es el contenido de una variante en una ubicación porque la
    placa se desarma al almacenarse; la `Move` de una propuesta es una `Move` normal; `RelocationChecks` es la única definición de
    «válido» y corre al calcular y al aprobar; el lector lee `stock_movements`, `tasks` y `task_lines` por nombre de columna; la FK a mano
    `FK_relocation_proposals_warehouse` fuera del snapshot; el candado `relocation-proposal` va antes de `task-seq`). `dotnet build src/Api`
    sin pipe, `git diff --cached` sin mojibake en las tildes de los mensajes. Commit `docs(wms): relocation rules and implementation notes`.

Revisión del bloque y de la rama: cada criterio de aceptación con su prueba, el `Up` revisado, ninguna escritura en `wms.tasks` al
calcular, los desvíos DV-1 a DV-18 nombrados para el comentario de cierre (DV-1 primero) y la tarjeta `[frontend]`
<https://trello.com/c/ixG5V2JW> con el contrato verificado (placa nula y campos agregados).
