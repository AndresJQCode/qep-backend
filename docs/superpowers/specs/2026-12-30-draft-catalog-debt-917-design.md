# 917 - Deuda de los borradores que siguen el catálogo

- Tarjeta: 917 `[backend]` (https://trello.com/c/si4oI9Uu). Rama `chore/draft-catalog-debt-917`, desde `develop` `70d4e52ae`.
- Origen: spec 903 (`2026-12-28-draft-quotation-live-prices-903-design.md`), tarjeta https://trello.com/c/NppoAcye.

Abreviaturas: `Q/X` = `src/Modules/Quotations/Modules.Quotations.X`; `BB` = `src/BuildingBlocks/BuildingBlocks.Infrastructure/Messaging`;
`QT` = `tests/Modules/Quotations/Modules.Quotations.IntegrationTests`.

## 1. Qué y por qué

Criterio de la tarjeta, literal: «Cada pendiente corregido con su prueba, o descartado con evidencia en el código». Se corrigen los
cinco; ninguno se descarta.

- **CA-1.** «La expansión de `catalog.pricing.changed.v1` no reparte por tenant ni junta eventos de tenant pendientes; con miles de
  borradores puede demorar a otros».
- **CA-2.** «CA-10 (reparto entre tenants) sólo se prueba en la cola, no con el procesador».
- **CA-3.** «Si fallan el descarte o el reagendado dentro del `catch`, se corta el resto del lote hasta el siguiente despertar».
- **CA-4.** «`ListDueAsync` ordena todas las filas vencidas en cada lote; el costo crece con la cola».
- **CA-5.** «`RetryDelays`, `ErrorAfterAttempts` y los dos logs de intento están repetidos en los procesadores de Quotations».

Prototipo: ninguno.
Necesidad: ninguna
Evidencia: ninguna

Sin contrato HTTP y sin evento nuevo. Una migración **sólo aditiva**: un índice.

Lo verificado:

- `ClaimedOutboxConsumer.ProcessBatchAsync` toma 20 mensajes por `OccurredAt`, sin mirar de quién son. Con 400 mensajes de un tenant
  (una sincronización de Shopify), el de otro espera 20 pasadas, y entre pasada y pasada `QuotationsCatalogEventsWorker` actualiza hasta
  50 borradores. La demora es real.
- `CatalogPricingChanges.Message` y el script de `ops/` escriben el tenant en `correlation_id`. El índice
  `IX_outbox_messages_correlation_occurred` ya existe.
- `DraftCatalogRefreshQueue.ListDueAsync` numera con `row_number()` todas las filas vencidas. Un tenant solo avanza 10 por lote, así
  que N borradores cuestan N/10 lotes de N filas leídas. El índice actual (`next_attempt_at`) no lo evita.
- `ProcessAsync` del procesador de borradores no protege lo que hace dentro de sus dos `catch`: la excepción sale de `ProcessBatchAsync`.
- La repetición de CA-5 está en cinco archivos: Wms, Support, Customer, Catalog y `DraftCatalogRefreshProcessor`.

## 2. Diseño

Términos: **Espacio de trabajo** es `Tenant` (glosario); aquí se dice «tenant», como el código. «Borrador» es una `Quotation` que cumple
`FollowsLiveData`. No hay términos nuevos.

### CA-1a. El lote se reparte entre tenants

En `BB`, opcional y apagado por defecto: los demás consumidores conservan su consulta actual, sin cambios.

- `ClaimedOutboxOptions`: parámetro final `bool fairByCorrelation = false` y propiedad `FairByCorrelation`. Su comentario dice que sólo
  sirve si el evento lleva en `correlation_id` a quien se reparte (aquí, el tenant).
- `InboxClaims.FairBatch<TInbox>(DbContext, string consumer, IReadOnlyList<string> eventNames, DateTimeOffset now, int take)` devuelve el
  `FormattableString`, armado con el `Sql(...)` privado y `InboxTable.Resolve`:

```sql
SELECT ranked.*
FROM (
    SELECT o.*, row_number() OVER (PARTITION BY o.correlation_id ORDER BY o.occurred_at, o.id) AS place
    FROM platform.outbox_messages o
    WHERE o.event_name = ANY({eventNames})
      AND NOT EXISTS (
          SELECT 1 FROM {table} i
          WHERE i.consumer = {consumer} AND i.message_id = o.id
            AND (i.processed_at IS NOT NULL OR i.claimed_until >= {now}))
) ranked
ORDER BY ranked.place, ranked.occurred_at, ranked.id
LIMIT {take}
```

- `ClaimedOutboxConsumer.ProcessBatchAsync`: con `FairByCorrelation` arma `pending` con `Set<TRecord>().FromSql(...).AsNoTracking()`, sin
  componer nada encima; sin él, la consulta de hoy.

Primero va el mensaje más viejo de cada tenant, después el segundo de cada uno. No hay tope por tenant: uno solo usa los 20 puestos.
Reclamo, reintentos, `BatchSize` y el valor devuelto no cambian, así que dos réplicas siguen repartiéndose por el reclamo. El orden entre
mensajes no importa: el borrador relee el catálogo (spec 903 §3.1).

- Decisión tomada: reparto opcional en el consumidor genérico; alternativa: un lote propio en Quotations, descartada porque duplica el reclamo y los reintentos; se deshace con: quitar `fairByCorrelation: true` de `QuotationsCatalogEventsProcessor`; fuente: `ClaimedOutboxConsumer.cs`, `CampaignDispatchStore.cs` (mismo `row_number` por grupo).
- Decisión tomada: SQL crudo para el lote repartido; alternativa: LINQ contando los anteriores de cada mensaje, descartada porque es cuadrática; se deshace con: revertir el commit; fuente: `InboxClaims.cs`, que ya escribe SQL sobre `InboxTable`.

### CA-1b. Un mensaje de todo el tenant termina los que ya cubre

`variantIds: null` encola todos los borradores vivos del tenant, así que cubre cualquier otro mensaje suyo ya visible. En
`QuotationsCatalogEventsProcessor.ProcessAsync`, dentro de la transacción y sólo si `effective.VariantIds is null`:

1. **Antes de encolar,** `ListCoveredAsync` lee por LINQ hasta `MaxCovered = 500` mensajes: mismo `EventName`, `CorrelationId ==
   tenantId.ToString()`, distinto del actual y **sin fila en el inbox** para este consumidor, por `OccurredAt`. De ésos quedan sólo los que
   `CatalogEventPayloads.TryReadPricingChanged` lee y cuyo `TenantId` es el mismo: uno malformado sigue su camino y deja su log.
2. `EnqueueAsync`, como hoy.
3. `claims.FinishUnclaimedAsync(message, ids, ct)`, nuevo en `ClaimedOutboxConsumer`. Exige la transacción de quien llama, como
   `MarkProcessedAsync` (misma excepción), y usa `InboxClaims.FinishUnclaimedAsync<TInbox>`:

```sql
INSERT INTO {table} (consumer, message_id, processed_at, claimed_until, attempts)
SELECT {consumer}, id, {now}, {now}, 0 FROM unnest({ids}) AS id ORDER BY id
ON CONFLICT (consumer, message_id) DO NOTHING
```

4. `MarkProcessedAsync` y commit, como hoy.

Por qué no se pierde nada:

- La lista se lee antes de encolar. Un mensaje visible ahí ya tiene su cambio confirmado, y cada borrador relee el catálogo después. Uno
  que llegue más tarde no está en la lista y se procesa aparte.
- Todo va en una transacción: si falla el encolado, ninguno queda terminado.
- Un mensaje con fila en el inbox (reclamado por otra réplica, o esperando reintento) no se toca.
- Si otra réplica intenta reclamar uno de la lista, su `INSERT` espera el commit y después encuentra `processed_at`: lo salta.
- Todas toman candados en el mismo orden (filas de la cola por id, inbox por id, la marca propia), así que no se cruzan.

La carrera R1 del spec 903 (un borrador que se crea en el mismo instante del cambio) sigue igual de aceptada.

- Decisión tomada: sólo el mensaje de todo el tenant termina a otros; alternativa: unir también los de variantes, descartada porque el reparto ya evita que demoren a otros y la cola ya los junta por borrador; se deshace con: quitar `ListCoveredAsync` y su llamada; fuente: `DraftCatalogRefreshQueue.EnqueueAsync`.

### CA-2. El reparto, probado con los procesadores

Dos pruebas en `DraftCatalogRefreshProcessorTests`: una de la cola y otra de un tick completo, desde el mensaje. No hace falta volumen:
basta pasar del tamaño del lote (60 filas contra 50; 45 mensajes contra 20).

- Decisión tomada: las filas del tenant ocupado apuntan a cotizaciones que no existen; alternativa: crear 60 borradores por la API, descartada porque tarda y recorre el mismo camino (toma, comprobación y commit); se deshace con: sembrar borradores reales; fuente: `CatalogPricingApplier.ApplyAsync` (devuelve `false` si no existe).

### CA-3. Un fallo al descartar o reagendar no corta el lote

En `DraftCatalogRefreshProcessor`, los dos `catch` llaman a un solo método:

```csharp
private async Task<bool> SettleAsync(
    DraftCatalogRefresh refresh, Func<IDraftCatalogRefreshQueue, DateTimeOffset, Task> settle, CancellationToken cancellationToken)
```

Abre su scope, llama `settle(queue, clock.UtcNow)` y devuelve `true`. Si lanza algo que no sea `OperationCanceledException`, lo registra
en `Error` (id, tenant y que la fila se queda) y devuelve **`false`**. La fila no se pierde: la transacción del borrador ya se deshizo.

- Decisión tomada: `false` cuando la fila no se movió; alternativa: `true`, descartada porque con la base caída el worker giraría sin espera sobre la misma fila; se deshace con: cambiar el valor devuelto; fuente: `QuotationsOutboxWorker.cs` (`true` pide otro tick enseguida; `false` espera el timbre o la red de seguridad).

### CA-4. El lote lee sólo lo que va a tomar

Índice nuevo `IX_draft_catalog_refreshes_tenant_due` en `(tenant_id, next_attempt_at, quotation_id)`, declarado en
`ConfigureDraftCatalogRefresh`; migración `AddDraftCatalogRefreshTenantIndex`. `ListDueAsync` salta de tenant en tenant por el índice y
toma 10 de cada uno:

```sql
WITH RECURSIVE tenants AS (
    (SELECT r.tenant_id FROM quotations.draft_catalog_refreshes r ORDER BY r.tenant_id LIMIT 1)
    UNION ALL
    SELECT (SELECT r.tenant_id FROM quotations.draft_catalog_refreshes r
            WHERE r.tenant_id > t.tenant_id ORDER BY r.tenant_id LIMIT 1)
    FROM tenants t
    WHERE t.tenant_id IS NOT NULL
)
SELECT due.quotation_id, due.tenant_id, due.requested_at, due.next_attempt_at, due.attempts
FROM tenants t
CROSS JOIN LATERAL (
    SELECT r.*, row_number() OVER (ORDER BY r.next_attempt_at, r.quotation_id) AS place
    FROM quotations.draft_catalog_refreshes r
    WHERE r.tenant_id = t.tenant_id AND r.next_attempt_at <= {at}
    ORDER BY r.next_attempt_at, r.quotation_id
    LIMIT {PerTenant}
) due
ORDER BY due.place, due.next_attempt_at
LIMIT {BatchSize}
```

El resultado es el de hoy. El costo pasa de todas las filas vencidas a unas 10 por tenant con cola. El SQL queda en
`internal static FormattableString DueSql(DateTimeOffset at)`, para que la prueba mida la misma consulta que corre. Se ejecuta sin
componer nada encima (`AsNoTracking().ToListAsync()`).

La migración crea el índice de forma normal, no concurrente: la tabla se vacía sola y es pequeña. Es compatible con réplicas viejas.

- Decisión tomada: corregirlo con un índice aditivo; alternativa: descartarlo porque hay una sola fila por borrador, rechazada porque esa cota crece con los datos y el costo total es cuadrático; se deshace con: revertir el commit y el `Down`; fuente: `20261228224318_AddDraftCatalogRefreshes.cs`, `DraftCatalogRefreshQueue.cs`.
- Decisión tomada: el índice viejo `IX_draft_catalog_refreshes_next_attempt_at` se queda; alternativa: quitarlo en la misma migración, descartada porque las réplicas viejas lo usan durante el despliegue; se deshace con: un `DropIndex` en una versión posterior; fuente: `.claude/rules/build-y-despliegue.md` (expand/contract).

### CA-5. Una sola política de reintento

`Q/Infrastructure/Messaging/QuotationsRetryPolicy.cs`, `internal static partial class`:

- `Delays` (5 s, 30 s, 5 min), `ErrorAfterAttempts = 3` y `LevelFor(int attempt)`: `Warning` antes del tercero, `Error` desde ahí.
- `LogOutboxFailure(ILogger logger, Exception exception, QuotationsOutboxMessage record, int? attempts, string consequence)`: sin intento,
  el log de reclamo fallido en `Warning`; con intento, un solo `[LoggerMessage]` con el nivel como parámetro, el id, el evento, el
  intento y la consecuencia.

Los cuatro procesadores de outbox borran sus dos constantes y sus tres logs (reclamo, intento e intento repetido), y pasan la consecuencia
que hoy está en su mensaje de `Error`. Wms sigue contando `RecordWmsPackedFailure` sólo cuando hay intento.
`DraftCatalogRefreshProcessor` usa `Delays`, `LevelFor` e `InboxClaims.LeaseFor(Delays, attempt)`; sus dos logs de intento quedan en uno,
propio porque habla de una cotización. Los tiempos y los niveles no cambian; el texto sí, y nada del repo lo busca.

- Decisión tomada: política compartida sólo dentro de Quotations; alternativa: subirla a BuildingBlocks para todos los módulos, descartada porque la tarjeta sólo nombra Quotations y Identity usa otro umbral (4); se deshace con: revertir el commit; fuente: búsqueda de `ErrorAfterAttempts` en `src/`. `ExportJob.RetryDelays` es otra regla, del dominio, y no se toca.

## 3. Código a imitar

- Lote repartido: `src/Modules/Messaging/Modules.Messaging.Infrastructure/Campaigns/CampaignDispatchStore.cs`.
- Sentencias del inbox y su envoltorio con transacción: `BB/InboxClaims.cs` (`RenewAsync`) y `BB/ClaimedOutboxConsumer.cs` (`MarkProcessedAsync`).
- Pieza compartida del módulo: `Q/Infrastructure/Messaging/QuotationsOutboxWorker.cs`.
- Fallo secundario que no corta el lote: `ScheduleRetryAsync` privado de `BB/ClaimedOutboxConsumer.cs`; aquí, además, se registra.
- Migración: `Q/Infrastructure/Persistence/Migrations/20261228224318_AddDraftCatalogRefreshes.cs`.
- Pruebas: `GenericClaimedOutboxConsumerTests` y `GenericInboxClaimsTests` (Storage), `HrDocumentReleaseProcessorTests` (niveles),
  `DraftCatalogRefreshProcessorTests` (`BreakAsync`, `OnError`), `OutboxPollingIndexTests` (`EXPLAIN` con Npgsql).

## 4. Reglas del repo que aplican

- `CLAUDE.md`: TDD, el `Up` no borra datos, commits con `Session:`, ejecución por bloques.
- `.claude/rules/quotations-pos-catalog.md`: `EnqueueAsync` repite `FollowsLiveData`; no se cambia su `WHERE`.
- `.claude/rules/build-y-despliegue.md`: expand/contract y `MultiReplicaInventory` con su evidencia.
- `.claude/rules/pruebas-y-entorno-local.md`: una prueba con DDL usa base propia (`StartDatabaseAsync`), no el préstamo.

## 5. Archivos

Producción:

- `BB/ClaimedOutboxOptions.cs`: `FairByCorrelation`.
- `BB/InboxClaims.cs`: `FairBatch` y `FinishUnclaimedAsync`.
- `BB/ClaimedOutboxConsumer.cs`: el lote repartido y `FinishUnclaimedAsync`; actualiza su comentario «Lote».
- `Q/Infrastructure/Messaging/QuotationsRetryPolicy.cs` (nuevo): curva, umbral, nivel y logs de fallo.
- `Q/Infrastructure/Messaging/QuotationsCatalogEventsProcessor.cs`: reparto, mensajes cubiertos y política compartida.
- `Q/Infrastructure/Messaging/QuotationsCustomerEventsProcessor.cs`, `QuotationsSupportEventsProcessor.cs`,
  `QuotationsWmsEventsProcessor.cs`: política compartida.
- `Q/Infrastructure/Messaging/DraftCatalogRefreshProcessor.cs`: `SettleAsync` y política compartida.
- `Q/Infrastructure/Persistence/DraftCatalogRefreshQueue.cs`: `DueSql` y `ListDueAsync`.
- `Q/Infrastructure/Persistence/QuotationsDbContext.cs`: el índice.
- `Q/Infrastructure/Persistence/Migrations/<fecha>_AddDraftCatalogRefreshTenantIndex.cs` (nuevo): sólo `CreateIndex`; el `Down` lo quita.

Pruebas:

- `tests/Modules/Quotations/Modules.Quotations.UnitTests/QuotationsRetryPolicyTests.cs` (nuevo): niveles y curva.
- `QT/DraftCatalogRefreshProcessorTests.cs`: CA-1b, CA-2 y CA-3.
- `QT/DraftCatalogRefreshQueueTests.cs`: CA-4.
- `tests/Modules/Storage/Modules.Storage.IntegrationTests/GenericClaimedOutboxConsumerTests.cs` y `GenericInboxClaimsTests.cs`: las piezas de `BB`.
- `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`: sólo la evidencia (líneas y mecanismo) de los workers de Quotations
  cuyo archivo cambió. Ninguna entrada ni clasificación nueva.

Documentos:

- `README.md`, «Los borradores siguen el precio y el impuesto del catálogo»: el reparto de los mensajes y la migración nueva.
- `.claude/rules/quotations-pos-catalog.md`, punto del spec 903: `correlation_id` tiene que ser el tenant (lo usa el reparto), y la lista de
  mensajes cubiertos se lee antes de encolar.

## 6. Pasos

Un implementador, en dos bloques. Un commit por paso.

**Bloque A**

1. **CA-5.** Prueba primero: `QuotationsRetryPolicyTests.TheLogLevelFollowsTheAttempt` (1 y 2 `Warning`; 3 y 4 `Error`),
   `AFailedClaimIsAWarning` (intento `null`) y `TheDelaysAreFiveSecondsThirtySecondsAndFiveMinutes` (literales). El RED es de compilación.
   Después, la clase y los cinco procesadores.
2. **CA-3.** En `DraftCatalogRefreshProcessorTests`, con el `next_attempt_at` del borrador roto puesto antes que el del sano:
   - `AFailedRescheduleDoesNotStopTheOthers`: `BreakAsync` más un disparador `BEFORE UPDATE` sobre la fila rota de la cola. Una pasada no
     lanza y devuelve `true`; el sano queda en 238.000; al quitar el disparador, la fila rota sigue ahí con `attempts = 0`.
   - `AFailedDiscardDoesNotStopTheOthers`: el roto no cabe (9.000.000 de unidades), y `OnError` crea en ese momento un disparador
     `BEFORE DELETE` sobre su fila. El sano se actualiza y la fila rota sigue.
   - `ABatchThatMovedNothingDoesNotAskForAnother`: sólo el roto y su reagendado falla; la pasada devuelve `false`.

   `QueuedAsync` cuenta con un `UPDATE`: quita el disparador antes de llamarlo. Después, `SettleAsync`.
3. **CA-4.** En `DraftCatalogRefreshQueueTests`:
   - `TheBatchReadsOnlyWhatItCanTake` (RED): inserta 5.000 filas vencidas de un tenant y una de otro con `generate_series`, corre
     `ANALYZE` sobre la tabla y `EXPLAIN (ANALYZE, FORMAT JSON)` sobre `DueSql`. La suma de `Actual Rows` × `Actual Loops` de los nodos que
     leen la tabla es menor que 100. Para ver el RED, extrae primero `DueSql` con la consulta actual.
   - `TheOldestOfEachTenantComesFirst`: seis tenants con 12 filas vencidas y uno con una sola, que vence de última, más una fila futura.
     Salen 50, el solitario está, ninguno pasa de 10 y la futura no sale. Pasa desde el principio: protege el resultado.

   Después, el índice, la migración y la consulta. Revisa que el `Up` sólo tenga `CreateIndex`.

**Bloque B**

4. **CA-1a, pieza genérica.** En `GenericClaimedOutboxConsumerTests`, `AFairBatchStartsWithTheOldestOfEachCorrelation`: 25 mensajes de una
   correlación y después uno de otra; el lote trae 20 y el de la otra está. `ADefaultBatchKeepsTheArrivalOrder`: los mismos, sin la
   opción; no está. Después, la opción y `FairBatch`.
5. **CA-1b, pieza genérica.** En `GenericInboxClaimsTests`, `FinishingUnclaimedMessagesLeavesTheClaimedOnesAlone`: de dos ids, el que no
   tiene fila queda procesado y ya no se puede reclamar; el reclamado conserva `processed_at` nulo, su reclamo y sus intentos. En
   `GenericClaimedOutboxConsumerTests`, `FinishingOthersWithoutTheCallersTransactionThrows`. Después, los dos métodos.
6. **CA-1 y CA-2, con los procesadores.** En `DraftCatalogRefreshProcessorTests`, con un ayudante `PublishAsync(fx, variantIds, occurredAt)`
   sacado de `ACatalogMessageRefreshesTheDraft`:
   - `ABusyTenantDoesNotDelayTheChangeOfAnother` (CA-1a y CA-2): 45 mensajes viejos de variantes de un tenant y uno nuevo de otro. Una pasada de
     `QuotationsCatalogEventsProcessor` y una de `DraftCatalogRefreshProcessor` dejan el borrador del segundo con el precio nuevo.
   - `ABusyQueueDoesNotDelayTheDraftOfAnotherTenant` (CA-2): 60 filas viejas de un tenant registrado y el borrador real de otro. Una sola
     pasada lo actualiza y deja 50 filas del primero. Pasa desde el principio y el reporte lo dice; compruébala cambiando un momento el
     `ORDER BY` final a `due.next_attempt_at` y devolviéndolo con Edit.
   - `AWholeCatalogMessageFinishesTheOnesItCovers` (CA-1b): uno de todo el tenant y 30 posteriores del mismo tenant, de variantes y de todo.
     Tras una pasada, los 31 están procesados, y al vaciar la cola los dos borradores tienen el precio nuevo y subieron una sola versión.
   - `AMessageClaimedByAnotherReplicaIsNotFinished` (CA-1b): uno de los posteriores tiene un reclamo vigente en el inbox; sigue sin procesar.
   - `AFailedExpansionFinishesNothing` (CA-1b): un disparador `BEFORE INSERT` sobre la cola lanza; ningún mensaje queda procesado. Al
     quitarlo y vencer los reclamos, todo se procesa y el borrador cambia.

   Después, `fairByCorrelation: true` y `ListCoveredAsync`.
7. **Cierre.** `MultiReplicaInventory`, README y regla. Corre `ArchitectureTests`, las unitarias de Quotations y, una vez, las clases de
   integración tocadas más `QuotationsCatalogEventsConsumerTests`, `QuotationsCustomerEventsConsumerTests` y las de Wms y Support de Quotations.

Cobertura: CA-1, pasos 4 a 6; CA-2, paso 6; CA-3, paso 2; CA-4, paso 3; CA-5, paso 1.

## 7. Atajos prohibidos

- Prender el reparto para todos los consumidores, o cambiar su consulta por defecto.
- Leer los mensajes cubiertos después de encolar, terminarlos fuera de la transacción o marcar uno con fila en el inbox.
- Un `catch` vacío en `SettleAsync`, o devolver `true` cuando la fila no se movió.
- Copiar el SQL de la cola en la prueba en vez de usar `DueSql`, o medir el tiempo de reloj.
- Quitar el índice viejo, o meter otra cosa en la migración.
- Subir o bajar `BatchSize`, `PerTenant` o las esperas para que pase una prueba.

## 8. Lo que queda al criterio del implementador

Nombres privados, el texto exacto de los logs, los ayudantes de prueba y cómo recorrer el JSON del plan.
