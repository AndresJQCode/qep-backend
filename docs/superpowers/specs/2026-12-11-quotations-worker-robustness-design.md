# Workers de Quotations con guarda de eliminación y agregado de pedido con `AsSplitQuery` — diseño

Rama: `fix/quotations-worker-robustness` · Base: `develop` `b05ad83bb`

## 1. Qué y por qué

**Pedido (copia literal de la tarjeta):**

> Quotations: (1) los workers de exportaciones, vencimiento y eventos WMS no consultan `ITenantDeletionState` (interfaz en
> src/Modules/Tenancy/Modules.Tenancy.Application/ITenantDeletionState.cs; ejemplos que sí la usan: Messaging
> ScheduledMessageExecutor/MediaCopyProcessor, Scheduling AppointmentReminderProcessor, Notifications OutboxDeliveryWorker, Wms
> WmsInventoryEventsProcessor). (2) `OrderRepository.WithAggregate` hace 3 `Include` de colección sin `AsSplitQuery`.

**Criterios de aceptación (de la tarjeta):**

1. Cada worker de Quotations salta sin error a un tenant en borrado: el de exportaciones (`ExportJobWorker` →
   `ExportJobRunner`), el de vencimiento (`QuotationExpirationWorker` → `QuotationExpirationProcessor`) y el de eventos WMS
   (`QuotationsWmsEventsWorker` → `QuotationsWmsEventsProcessor`). «Saltar» es no escribir nada de esa empresa (regla
   `tenancy-y-servicios`, «La guarda de eliminación»): ni estado, ni historia, ni evento, ni auditoría.
2. `OrderRepository.WithAggregate` usa `AsSplitQuery` y devuelve el mismo agregado (pedido con líneas, partes y comprobantes).
3. Una prueba por caso, RED antes que GREEN.

Por qué: la regla dice que un worker que escriba filas de una empresa pregunta antes por la solicitud de eliminación; los specs
2026-12-09 (R2) y 2026-12-10 (R5) dejaron registrados los consumidores de Quotations sin guarda. Sin ella, un vencimiento, un
Excel o un evento de empaque escriben en una empresa que el purgador ya vació (o está vaciando). Y tres `Include` de colección en
una sola consulta producen el producto cartesiano líneas × partes × comprobantes por cada lectura del pedido.

Prototipo: no aplica.
Necesidad: no aplica.
Evidencia: ninguna.

## 2. Diseño

Sin referencias nuevas entre módulos: `Modules.Quotations.Application.csproj` ya referencia `Modules.Tenancy.Application`
(lo usa `ITenantClock`), e Infrastructure lo ve por transitividad (`QuotationExpirationProcessor` ya importa
`Modules.Tenancy.Application`). `ITenantDeletionState` es scoped (`TenancyInfrastructureExtensions`, `TenantDeletionStateReader`);
se consulta sin caché, como manda la regla.

**D-1. Exportaciones — guarda en `ExportJobRunner.RunNextAsync` (Application).** Es la única costura por job; el worker sólo
abre el scope. Se inyecta `ITenantDeletionState deletionState` en el constructor primario de `ExportJobRunner`, como
`ScheduledMessageExecutor` (Messaging.Application). Justo después de `ClaimNextAsync` y **antes** de `HasExceededAttempts`:
si `await deletionState.IsDeletionRequestedAsync(job.TenantId, ct)` es `true`, devuelve el nuevo
`ExportJobRunOutcome.TenantBeingDeleted` **sin guardar nada** (ni `Fail`, ni evento, ni auditoría, ni llamar al procesador).
El job queda reclamado (`Processing`, `locked_until` a 10 min) y vence su lease hasta que `QuotationsTenantDataPurger` borre
`quotations.export_jobs` del tenant: es lo que la regla pide para «un trabajo reclamado». Antes de `HasExceededAttempts`
porque, si no, al quinto reclamo el job se cerraría `Failed` y publicaría el correo de falla en una empresa en borrado.
`ExportJobWorker.DrainAsync` sigue con el siguiente job (el reclamado no vuelve: su lease está en el futuro) y registra el
caso con un `LoggerMessage` nuevo en Warning, como hoy registra `LeaseLost`.

**D-2. Vencimiento — guarda por tenant en `QuotationExpirationProcessor` (Infrastructure).** Se inyecta
`ITenantDeletionState deletionState` (el procesador es scoped y el worker abre un scope por tick). Dentro del
`foreach (var byTenant in candidates.GroupBy(...))`, **antes** de `tenantClock.GetAsync`: con `true`, se registra (Warning,
`LoggerMessage` nuevo con `TenantId` y cantidad de candidatas) y `continue`. Las cotizaciones de ese tenant no se tocan, no se
agrega `QuotationHistoryEntry` ni auditoría; los demás tenants vencen igual. Mismo esqueleto que el salto por huso desconocido
que ya existe (`LogTenantSkipped`). Una consulta por tenant con candidatas, no por fila.

**D-3. Eventos WMS — guarda en `QuotationsWmsEventsProcessor.ProcessAsync` (Infrastructure).** Copia de
`WmsInventoryEventsProcessor.ProcessAsync`: el procesador es singleton, así que el puerto se resuelve del scope del mensaje
(`message.Services.GetRequiredService<ITenantDeletionState>()`). Dentro de la transacción, después de `TryReadPacked` y antes de
`applier.ApplyAsync`: con `true` para `packed.TenantId`, se registra en Warning (`LoggerMessage` nuevo, como `LogTenantDeleted`
de Wms) y el mensaje se marca procesado sin efecto (`Claims.MarkProcessedAsync` + `SaveChangesAsync` + `Commit`, como el payload
malformado). **No** suma `RecordWmsPackedFailure`: no es una falla y reintentarlo no cambia nada.

**D-4. `AsSplitQuery` en `OrderRepository.WithAggregate`.** Se agrega `.AsSplitQuery()` al final de la cadena de `Include`,
como `AgentRepository`, `ProductRepository` y `PurchaseOrderRepository`. Cubre los cinco llamadores (`FindByQuotationIdAsync`,
`FindUntrackedByIdAsync`, `FindByIdAsync`, `FindByExternalKeyAsync`, `FindByBuyerAsync`); todos son `SingleOrDefaultAsync` por
clave, sin `Skip/Take`, así que el split no necesita un orden estable. El comentario del método dice por qué (tres colecciones
en una consulta = producto cartesiano).

**Alternativas descartadas.**
- Guarda en `ExportJobWorker` y no en el runner: el runner es la pieza que decide el destino del job y la que tiene pruebas
  unitarias sin Postgres (`ExportJobRunnerTests`); en el worker la guarda quedaría fuera de esas pruebas.
- Cerrar el job de exportación `Failed` al ver la eliminación: escribe en la empresa (estado, evento de correo, auditoría),
  contra la regla.
- Filtrar en SQL los tenants en borrado (en `ClaimNextAsync` o en la consulta de vencimiento) con un `JOIN` a
  `tenancy.tenant_deletions`: SQL crudo entre módulos, que la regla `sql-entre-modulos` reserva al Bootstrapper; el puerto ya
  existe.
- Configurar `UseQuerySplittingBehavior(SplitQuery)` en `QuotationsDbContext`: cambia todas las consultas del módulo, no sólo el
  agregado; ningún módulo lo hace así.

**Fuera de alcance (no lo pide la tarjeta):** `OrderBrowserIpPurgeWorker` (sólo anula `browser_ip` vencidas; no crea filas) y
`SearchByBuyerAsync` (dos `Include` con `Skip/Take`). Se nombran en el cierre por si el owner quiere su tarjeta.

## 3. Código a imitar

| Pieza | Imitar |
| --- | --- |
| Guarda en un runner de Application con puerto inyectado | `src/Modules/Messaging/Modules.Messaging.Application/ScheduledMessageExecutor.cs` (`ExecuteAsync`, primeras líneas) |
| Guarda en un consumidor del outbox singleton, procesado sin efecto | `src/Modules/Wms/Modules.Wms.Infrastructure/Messaging/WmsInventoryEventsProcessor.cs` (`ProcessAsync`, `LogTenantDeleted`) |
| Salto de un tenant en un barrido agrupado | `QuotationExpirationProcessor.LogTenantSkipped` (mismo archivo) y `src/Modules/Scheduling/Modules.Scheduling.Infrastructure/Reminders/AppointmentReminderProcessor.cs:141` |
| `AsSplitQuery` en el agregado | `src/Modules/Ai/Modules.Ai.Infrastructure/Persistence/AgentRepository.cs:40`, `src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchaseOrderRepository.cs:44` |
| Doble de `ITenantDeletionState` en unitarias | `tests/Modules/Automations/Modules.Automations.UnitTests/RunProcessorTests.cs:1279` (`TenantDeletions(Guid? deleted)`) |
| Pedir la eliminación en una prueba de integración | `tests/Modules/Wms/Modules.Wms.IntegrationTests/InventoryEventsConsumerTests.cs:292-305` (`ITenantDeletionRepository.Add(TenantDeletion.Request(...))` + `ITenancyUnitOfWork.SaveChangesAsync`) |
| Contar comandos de un `DbContext` | `tests/Modules/Customers/Modules.Customers.IntegrationTests/CustomerDeletionAcrossModulesTests.cs` (`CommandCounter` con `AsyncLocal`, `ConfigureDbContext<...>(o => o.AddInterceptors(...))`) |

## 4. Reglas del repo que aplican

- `.claude/rules/tenancy-y-servicios.md`, «Eliminar una empresa» → «La guarda de eliminación»: pregunta por la solicitud, sin
  caché; un trabajo reclamado se suelta sin efecto y vence su lease; prueba con la eliminación pedida por el agregado
  `TenantDeletion`, caso `…TenantBeingDeleted…` junto a las pruebas de cada worker.
- `.claude/rules/pruebas-y-entorno-local.md`: hosts del pool sin workers (las pruebas llaman al procesador directo); una prueba
  con interceptor de `DbContext` (`ConfigureDbContext`) o que reclama filas de toda la base levanta su propio host o usa el
  patrón que ya usa su clase; `$env:Seed__Enabled = "false"` en esta máquina.
- `.claude/rules/quotations-pos-catalog.md`: sin regla específica para estas piezas; se lee por estar en el módulo.
- `CLAUDE.md` del repo: TDD con evidencia literal; `Application` no referencia EF Core (la guarda del runner usa sólo el
  puerto); editar `.cs` con la herramienta de edición, no con `Set-Content`; commits con `Session:` y `Co-Authored-By:`.
- `.claude/rules/sql-entre-modulos.md`: motivo del descarte del `JOIN` a `tenancy.tenant_deletions` (§2).

## 5. Archivos

Producción (modificar):

- `src/Modules/Quotations/Modules.Quotations.Application/ExportJobRunner.cs`: `ExportJobRunOutcome.TenantBeingDeleted`;
  parámetro `ITenantDeletionState deletionState` en el constructor; guarda tras el reclamo (D-1).
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Exports/ExportJobWorker.cs`: `LoggerMessage` Warning para
  `TenantBeingDeleted` en `DrainAsync`.
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Expiration/QuotationExpirationProcessor.cs`: parámetro
  `ITenantDeletionState`, salto por tenant y su `LoggerMessage` (D-2).
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Messaging/QuotationsWmsEventsProcessor.cs`: guarda, `LoggerMessage`
  y comentario `<para>` en el `summary` (D-3).
- `src/Modules/Quotations/Modules.Quotations.Infrastructure/Persistence/OrderRepository.cs`: `.AsSplitQuery()` en
  `WithAggregate` y su comentario (D-4).

Pruebas:

- `tests/Modules/Quotations/Modules.Quotations.UnitTests/ExportJobRunnerTests.cs` (modificar): doble `TenantDeletions` en el
  `Harness` (el constructor nuevo obliga a pasarlo; por defecto ningún tenant en borrado) y dos pruebas nuevas.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/QuotationExpirationApiTests.cs` (modificar): una prueba nueva.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/WmsOrderPackedConsumerTests.cs` (modificar): una prueba nueva.
- `tests/Modules/Quotations/Modules.Quotations.IntegrationTests/OrderRepositorySplitQueryTests.cs` (crear): la prueba del
  agregado con su contador de comandos.

Sin migraciones, sin contratos HTTP, sin cambios en `docs/estado.md` desde la rama.

## 6. Pasos

Todo en un bloque (cinco archivos chicos del mismo módulo). Cada paso, su commit. Integración filtrada por nombre de prueba.

1. **Exportaciones (unitarias).**
   - RED (compilación, sin contenedores): en `ExportJobRunnerTests`,
     `AJobOfATenantBeingDeletedIsLeftClaimedWithoutSavingAnything`: con el tenant del job en borrado, `RunNextAsync` devuelve
     `ExportJobRunOutcome.TenantBeingDeleted`, el job sigue `ExportJobStatus.Processing`, el procesador stub no se llamó (o no
     hay stub registrado y aun así no sale `NoProcessor`), `harness.Events.Ready` y `Failed` vacíos,
     `harness.Audit.Entries` vacío y `harness.UnitOfWork.Saves == 0`. Y
     `AnExhaustedJobOfATenantBeingDeletedIsNotFailed`: un job con `Attempts > ExportJob.MaxAttempts` del tenant en borrado da
     `TenantBeingDeleted`, no `Failed`, y `Events.Failed` vacío. Falla por compilación (no existe el valor del enum ni el
     parámetro); evidencia: la salida del `dotnet build` del proyecto de unitarias.
   - GREEN: D-1 en `ExportJobRunner` y el doble en el `Harness`; `dotnet test` de `Modules.Quotations.UnitTests` filtrado
     `FullyQualifiedName~ExportJobRunnerTests` (las existentes siguen en verde con «ningún tenant en borrado»).
   - Luego el log de `ExportJobWorker` (sin prueba propia: es un `LoggerMessage`; `DrainAsyncLogsHowLongEachJobTook` sigue
     verde).
   - Commit: `fix(quotations): skip export jobs of a tenant being deleted`.

2. **Vencimiento (integración).**
   - RED: en `QuotationExpirationApiTests`, `SweepSkipsTheQuotationsOfATenantBeingDeleted`: dos tenants con una cotización
     `Sent` vencida ayer cada uno (mismo armado que `SweepExpiresASentQuotationPastItsValidUntil`); se pide la eliminación del
     primero por `TenantDeletion.Request` + `ITenancyUnitOfWork`; tras `RunExpirationSweepAsync`, la del primero sigue `Sent`
     y sin `QuotationHistoryEntry` `Expired` (leído por `QuotationsDbContext`, no por la API, que el guard de eliminación podría
     cortar), y la del segundo queda `Expired`. Falla porque hoy vence las dos.
   - GREEN: D-2. Filtro: `FullyQualifiedName~SweepSkipsTheQuotationsOfATenantBeingDeleted`, y al cerrar el bloque
     `FullyQualifiedName~QuotationExpirationApiTests`.
   - Commit: `fix(quotations): skip expiring quotations of a tenant being deleted`.

3. **Eventos WMS (integración).**
   - RED: en `WmsOrderPackedConsumerTests`, `APackedEventOfATenantBeingDeletedIsProcessedWithoutEffect`: pedido abierto sin
     preparar; se pide la eliminación del tenant; se publica `wms.outbound.packed.v1` y se vacía el lote. Afirma: el pedido
     sigue sin preparar (`FulfillmentStatus` distinto de `Prepared`, leído por `QuotationsDbContext`), `PreparedOriginsAsync`
     vacío para ese pedido, sin entrada `Prepared` en `OrderHistoryEntries`, y el mensaje marcado procesado en
     `quotations.inbox_messages` (no vuelve en el siguiente `ProcessBatchAsync`). Falla porque hoy lo prepara.
   - GREEN: D-3. Filtro: `FullyQualifiedName~APackedEventOfATenantBeingDeletedIsProcessedWithoutEffect`, y al cerrar el bloque
     `FullyQualifiedName~WmsOrderPackedConsumerTests`.
   - Commit: `fix(quotations): drop wms packed events of a tenant being deleted`.

4. **`AsSplitQuery` (integración).**
   - RED: `OrderRepositorySplitQueryTests.FindByIdLoadsTheWholeAggregateWithOneQueryPerCollection`: host propio con un
     `CommandCounter` (`DbCommandInterceptor`, `AsyncLocal`) en `QuotationsDbContext`; se crea un pedido por la API con al menos
     una línea y sus partes (y un comprobante si el harness ya tiene cómo, si no se dice en el cierre). Con el contador
     encendido, `IOrderRepository.FindByIdAsync` en un scope nuevo: afirma **5** comandos (pedido + tres colecciones + la colección propia `Order.Withholdings`, `OwnsMany`, que EF también divide; el plan decía 4 y la implementación lo corrigió) y que el
     pedido devuelto trae las líneas y las partes que se crearon (conteo e ids/roles contra lo que devolvió la API al crear) y
     sus comprobantes. Falla porque hoy es **1** comando.
   - GREEN: D-4. Filtro: `FullyQualifiedName~OrderRepositorySplitQueryTests`.
   - Commit: `perf(quotations): load the order aggregate with split queries`.

Cobertura: criterio 1 → pasos 1, 2 y 3; criterio 2 → paso 4; criterio 3 → RED/GREEN en cada paso. El gate
(`.\scripts\test-feature.ps1`) no lo corre el implementador.

## 7. Atajos prohibidos

- Atrapar la excepción o cerrar el job/mensaje como fallido para «saltar» el tenant: saltar es no escribir.
- Consultar la eliminación con caché, por `ITenantDirectory.GetStatusAsync` o con SQL a `tenancy.*` desde Quotations.
- Poner la guarda de exportaciones en el worker en vez del runner, o después de `HasExceededAttempts`.
- Contar el salto WMS como falla (`RecordWmsPackedFailure`) o dejarlo sin marcar procesado.
- Probar el split con un doble del `DbContext`, con `ToQueryString` sobre una copia de la consulta o leyendo el código: la
  prueba entra por `IOrderRepository` contra Postgres real.
- Simular `ITenantDeletionState` en las pruebas de integración: la eliminación se pide por el agregado `TenantDeletion`.
- Tocar `docs/estado.md` desde la rama.

## 8. Lo que queda al criterio del implementador

- Textos y nombres de los `LoggerMessage` nuevos (en inglés, como los vecinos) y su nivel exacto (Warning sugerido).
- Si la prueba WMS cabe en `sharedHost` (como sus hermanas) o necesita host propio: si el host compartido corre el worker de
  eliminación de empresas y purga al tenant durante la prueba, host propio con un comentario de una línea.
- Si la de vencimiento usa `RentAsync` como sus hermanas o host propio, según la regla de pruebas.
- Cómo sembrar el comprobante de pago en la prueba del agregado; si no hay camino corto en el harness, basta con líneas y partes
  y se registra en el cierre.
- Dónde vive el doble `TenantDeletions` de unitarias (clase privada del archivo de pruebas o archivo de dobles del proyecto).
