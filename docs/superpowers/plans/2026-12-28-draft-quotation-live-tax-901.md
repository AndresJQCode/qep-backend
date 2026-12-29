# 901 - Borradores con los datos tributarios vigentes del cliente: plan de implementación

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development to implement this plan. En este repo se
> ejecuta **por bloques** (`CLAUDE.md`, «Ejecución de planes»): un implementador y una revisión por bloque, un commit por tarea, un
> gate por rama.

**Goal:** Cuando cambian el excedente de IVA o las retenciones de un cliente, sus cotizaciones en borrador los toman, se recalculan y se
guardan solas.

**Architecture:** `CustomersUnitOfWork` detecta el cambio en el `ChangeTracker` y deja un evento en el outbox, en el mismo guardado. Un
consumidor nuevo de Quotations (`ClaimedOutboxConsumer`) relee al cliente y actualiza cada borrador en su propio guardado.

**Tech Stack:** .NET 10, EF Core sobre PostgreSQL, xUnit v3, Testcontainers (Kiri en Windows).

**Spec:** `docs/superpowers/specs/2026-12-28-draft-quotation-live-tax-901-design.md`. El spec manda; este plan dice dónde y con qué prueba.

## Global Constraints

- TDD: RED antes que GREEN, con la salida literal. Un RED de compilación se evidencia con el build, sin contenedores.
- Sin migración, sin contrato HTTP nuevo y sin referencias nuevas entre módulos. Si algo de esto parece necesario, para y dilo.
- No se tocan precios, descuentos ni tasas de las líneas, ni `PartyVatSurplus` ni las filas `Billing`.
- Textos visibles en español colombiano. Códigos, eventos y enums en inglés, tal como los fija el spec.
- Los `.cs` se editan con la herramienta de edición, con rutas absolutas del worktree
  `C:\Users\andre\OneDrive\Documentos2\repositories\QCode\templates\qep\qep-backend-worktrees\draft-live-tax-901`.
- El implementador corre sólo pruebas filtradas, en primer plano; nunca `.\scripts\test-feature.ps1`, que lo corre quien cierra la rama.
- Cada commit termina, tras una línea en blanco, con la línea `Session:` que pase quien lanza. Sin `Co-Authored-By`.
- `docs/estado.md` no se toca en la rama.

## Review Focus

1. **El asesor guarda el borrador justo cuando llega el evento:** espera no perder lo suyo ni quedar con el IVA viejo. → 2.4 y 3.1.
2. **Había editado a mano la tarifa de ReteICA y alguien marca el excedente del cliente:** espera conservar su tarifa. → 2.1.
3. **Un cliente con muchos borradores y uno que no cabe:** espera que los demás sí se actualicen y el mensaje termine. → 3.1.
4. **Facturación propia, y después vuelve a «datos del cliente»:** espera los datos vigentes, no los de cuando la creó. → 2.1 y 3.1.
5. **Fusionan dos clientes con datos distintos:** espera que los borradores movidos sigan al que queda. → 1.2 y 3.1.

## Comandos

Abreviaturas: `C/X` = `src/Modules/Customers/Modules.Customers.X`, `Q/X` = `src/Modules/Quotations/Modules.Quotations.X`,
`CT/X` = `tests/Modules/Customers/Modules.Customers.X`, `QT/X` = `tests/Modules/Quotations/Modules.Quotations.X`.

```powershell
dotnet test tests/Modules/<M>/Modules.<M>.UnitTests --filter "FullyQualifiedName~<F>"
dotnet test tests/Modules/<M>/Modules.<M>.IntegrationTests --filter "FullyQualifiedName~<F>" -e DOCKER_HOST=npipe://./pipe/kiri
dotnet test tests/Bootstrapper/Bootstrapper.UnitTests --filter "FullyQualifiedName~<F>"
dotnet test tests/ArchitectureTests/ArchitectureTests
```

**Ciclo de cada tarea**, que no se repite abajo:

- [ ] Escribir las pruebas nombradas.
- [ ] Correrlas con su filtro y verlas fallar por lo esperado.
- [ ] Implementar lo mínimo, con las firmas de «Produces».
- [ ] Correrlas y verlas pasar.
- [ ] Commit con el mensaje indicado.

---

## Bloque 1 - Customers publica el cambio

### Tarea 1.1: detectar el cambio

**Files:**
- Modify: `C/Application/CustomersIntegrationEvents.cs`
- Create: `C/Infrastructure/Persistence/CustomerTaxDataChanges.cs`
- Test: `CT/UnitTests/CustomerTaxDataChangesTests.cs`

**Produces:**

```csharp
// CustomersIntegrationEvents
public const string CustomerTaxDataChanged = "customers.customer.tax-data-changed.v1";

internal static class CustomerTaxDataChanges
{
    /// <summary>Un mensaje por cliente cuyos borradores hay que revisar; vacío si nada tributario cambió.</summary>
    public static IReadOnlyList<CustomersOutboxMessage> Collect(ChangeTracker changeTracker);
}
```

Reglas (spec §3.1), sobre `changeTracker.Entries()`, que ya corre `DetectChanges`:

- Un `Customer` en `Added` o `Deleted` no cuenta, ni sus filas hijas.
- `entry.Property(customer => customer.VatSurplus).IsModified` en un `Customer` `Modified`.
- Una entrada `CustomerTaxRate` o `CustomerWithholdingAgentCity` en `Added` o `Deleted`: el dueño es su propiedad sombra `CustomerId`
  (`OriginalValue` si está `Deleted`). `CustomerBillingProfileTaxRate` es otro tipo y no entra.
- `MergedIntoId` modificado y no nulo: el id del mensaje es el del que queda.
- Un mensaje por par empresa y cliente. `OccurredAt` es `UpdatedAt` del cliente que cambió; `CorrelationId`, el id del cliente del mensaje.
- Payload con un record privado `(Guid tenantId, Guid customerId)`, como `MediaReleasedPayload`.

**Pruebas.** El contexto sale de `CustomersDbContextFactory`, que no abre conexión; el cliente se adjunta con `Attach` y después se cambia
por los métodos del agregado:
- `ChangingTheVatSurplusPublishesOneMessage`: además fija el nombre literal del evento y las dos claves exactas del payload.
- `AddingAWithholdingRatePublishesOneMessage`, `RemovingAWithholdingRatePublishesOneMessage`
- `ChangingTheAgentCitiesPublishesOneMessage`
- `ChangingEverythingAtOncePublishesASingleMessage`
- `SavingTheSameTaxDataPublishesNothing`: `Update` con otro teléfono y el mismo excedente, y `SetWithholdingTaxRates` con las mismas tasas.
- `ANewCustomerPublishesNothing`
- `ABillingProfileChangePublishesNothing`
- `MergingPublishesForTheSurvivor`: dos fusionados en el mismo que queda dan un mensaje, con el id del que queda.

Filtro: `CustomerTaxDataChangesTests`. Commit: `feat(customers): detect customer tax data changes`

### Tarea 1.2: publicarlo en cada guardado

**Files:**
- Modify: `C/Infrastructure/Persistence/CustomersUnitOfWork.cs`
- Test: `CT/IntegrationTests/CustomerTaxDataChangedEventTests.cs`

`SaveChangesAsync` agrega los mensajes con `dbContext.Outbox.AddRange(CustomerTaxDataChanges.Collect(dbContext.ChangeTracker))` como
primera línea del `try`. Un comentario dice por qué vive aquí y no en cada handler (spec §3.1).

**Pruebas**, contando filas de `platform.outbox_messages` por `event_name` y `payload->>'customerId'`:
- `UpdatingTheVatSurplusPublishesTheEvent` y `UpdatingOnlyThePhonePublishesNothing`
- `UpdatingTheAgentCitiesPublishesTheEvent`
- `CompletingAnIncompleteCustomerWithSurplusPublishesTheEvent`
- `ARejectedUpdatePublishesNothing`: el PUT responde 412 y no queda ninguna fila.
- `ImportingAChangedSurplusPublishesOnlyForTheChangedCustomers`: dos filas que actualizan, una con cambio.
- `ImportingAChangedRetefuentePublishesTheEvent`
- `MergingPublishesForTheSurvivor`
- `ChangingABillingProfilePublishesNothing`

Filtro: `CustomerTaxDataChangedEventTests`. Al final del bloque corre también `CustomerMergeApiTests` y
`CustomerStatusAndImportApiTests`: son las que pasan por los caminos tocados.
Commit: `feat(customers): publish customer tax data changes to the outbox`

---

## Bloque 2 - Quotations actualiza los borradores

### Tarea 2.1: la regla en el agregado

**Files:**
- Create: `Q/Domain/CustomerTaxSync.cs`
- Modify: `Q/Domain/Quotation.cs`, junto a `ChangeClient`
- Modify: `Q/Domain/MunicipalReResolution.cs`
- Test: `QT/UnitTests/QuotationCustomerTaxSyncTests.cs`

**Produces:**

```csharp
/// <summary>Lo que cambió al traer los datos tributarios vigentes del cliente, para el historial.</summary>
/// <param name="VatSurplus">El valor nuevo; null si no cambió.</param>
public sealed record CustomerTaxSync(
    bool? VatSurplus, IReadOnlyList<WithholdingRate> Added, IReadOnlyList<WithholdingRate> Removed);

// Quotation
public bool FollowsCustomerTaxData { get; }
public CustomerTaxSync? SyncCustomerTaxData(
    bool customerVatSurplus, IReadOnlyList<WithholdingRate> customerWithholdings,
    MunicipalContext municipal, DateTimeOffset occurredAt);

// MunicipalReResolver (internal)
public static (IReadOnlyList<WithholdingRate> Rates, IReadOnlyList<WithholdingRate> Added, IReadOnlyList<WithholdingRate> Removed)
    FollowCustomer(
        IReadOnlyList<WithholdingRate> current, IReadOnlyList<WithholdingRate> customerRates,
        MunicipalContext municipal, Guid? operationCityId);
```

`FollowCustomer` aplica el spec §3.3: recorre `current` en su orden y conserva o quita, y después agrega lo nuevo. Una municipal se
conserva si no hay oferta de su tipo, o si `CustomerIsAgent` y su `CityId` es `operationCityId`. Las nuevas municipales salen de
`MunicipalWithholdings.ByCustomerRule` para los tipos sin fila conservada. Una municipal que llegue en `customerRates` no entra.

`SyncCustomerTaxData` devuelve `null` sin tocar nada si `!FollowsCustomerTaxData` o si nada cambió. Si cambió, asigna, llama
`ReplaceWithholdings(WithholdingSource.Customer, …)` sólo si cambiaron las tasas, y `Touch(null, occurredAt)`.

**Pruebas** (reusa los arreglos de `QuotationMunicipalWithholdingsTests` y `TestWithholdings`):
- `TurningTheSurplusOnRemovesTheVatAndBumpsTheVersion`: línea de 119.000 al 19 %, IVA 0, total 100.000, `UpdatedBy` igual.
- `TurningTheSurplusOffChargesTheVatAgain`
- `TheLinesKeepTheirPriceDiscountAndTaxRate`
- `ANewRateIsAddedAndARemovedOneLeaves`
- `AKeptRateKeepsItsPhotoWhenTheCatalogChanged`: mismo `TaxRateId` y otro porcentaje no es un cambio.
- `TheOrderOfTheRatesIsNotAChange`
- `AnEditedMunicipalPercentageSurvivesASurplusChange`
- `LosingTheAgentCityRemovesTheMunicipalRow`: con porcentaje editado, sale en `Removed` con `Overridden`.
- `BecomingAnAgentAddsTheCompanysRate`
- `OwnBillingKeepsItsTotalsAndItsSelections`, y después `UpdateDetails` a datos del cliente usa los vigentes.
- `FinalConsumerKeepsItsTotals`
- `NothingChangedReturnsNullAndKeepsTheVersion`
- `ADocumentThatDoesNotFollowTheCustomerIsLeftAlone` (`Theory`): enviada, anulada, eliminada, convertida, vencida y de proyecto.

Filtro: `QuotationCustomerTaxSyncTests`. Commit: `feat(quotations): let a draft follow its customer's tax data`

### Tarea 2.2: el texto del historial

**Files:**
- Modify: `Q/Application/QuotationChangeSummary.cs`
- Test: `QT/UnitTests/QuotationChangeSummaryTests.cs`

**Produces:** `public static string CustomerTaxDataSynced(CustomerTaxSync sync, HistoryFormat format)`, recortado con `Trim`.

Las partes van en este orden, separadas por «; »: «ahora tiene excedente de IVA» o «ya no tiene excedente de IVA»; «se agregó {nombre}» por
cada agregada; «se quitó {nombre}» por cada quitada, con « (se descartó la tarifa editada: {porcentaje})» si tenía una.

**Pruebas:** `CustomerTaxDataSyncedNamesOnlyWhatChanged` (`Theory`, una fila por parte y otra con todas) y
`CustomerTaxDataSyncedNamesTheDiscardedPercentage`, que usa `format.Percentage`.

Filtro: `CustomerTaxDataSynced`. Commit: `feat(quotations): describe the customer tax data change in the history`

### Tarea 2.3: buscar y aplicar

**Files:**
- Modify: `Q/Application/IQuotationRepository.cs`, `Q/Infrastructure/Persistence/QuotationRepository.cs`
- Create: `Q/Application/CustomerTaxDataApplier.cs`
- Modify: `src/Bootstrapper/Registration/QuotationsRegistration.cs`, junto a `ProjectEstimationTaskReassignedApplier`
- Modify: `QT/UnitTests/QuotationsTestDoubles.cs` (`StubQuotationRepository`)
- Test: `QT/UnitTests/CustomerTaxDataApplierTests.cs`

**Produces:**

```csharp
// IQuotationRepository
Task<IReadOnlyList<QuotationId>> ListDraftIdsFollowingCustomerAsync(
    Guid tenantId, Guid clientId, CancellationToken cancellationToken);

public sealed class CustomerTaxDataApplier(
    IQuotationRepository repository, IQuotationCustomerLookup customerLookup, IQuotationWithholdingLookup withholdingLookup,
    ITenantClock tenantClock, ITenantDirectory tenantDirectory, IQuotationAuditPublisher auditPublisher)
{
    public const string AuditAction = "quotation.quotation.customer_tax_synced";

    /// <summary>true si el borrador cambió. No guarda: guarda el procesador.</summary>
    public Task<bool> ApplyAsync(Guid tenantId, QuotationId quotationId, DateTimeOffset now, CancellationToken cancellationToken);
}
```

- La consulta parte de `Live`, filtra lo mismo que `FollowsCustomerTaxData` (`ProjectStage == null` por el plan) y ordena por `CreatedAt`.
- `ApplyAsync` lee la cotización con `FindAsync`; si no está o ya no sigue al cliente, devuelve `false` sin leer nada más.
- Usa **`quotation.ClientId`**, no el del evento: pudo cambiar de cliente. Si `FindAsync` del cliente da `null`, devuelve `false`.
- Las tasas, la fecha del documento y el contexto municipal salen igual que en `ChangeQuotationClientHandler`.
- Con cambios: `EnsureAmountsFit()`, una entrada `Edited` con `memberId: null` y `PublishBySystem`. Formato con `HistoryFormat.ReadAsync`.

**Pruebas:** `ItRecordsOneHistoryEntryAndOneAudit`, `NothingChangedLeavesNoTrace`, `ASentQuotationDoesNotReadTheCustomer`,
`AMissingCustomerChangesNothing`, `ItUsesTheClientOfTheQuotation`, `AnAmountThatDoesNotFitThrowsBeforeRecording`.

Filtro: `CustomerTaxDataApplierTests`. Commit: `feat(quotations): apply the customer's current tax data to a draft`

### Tarea 2.4: el consumidor

**Files:**
- Modify: `Q/Application/QuotationsSubscribedEvents.cs` (`CustomerTaxDataChanged`)
- Create: `Q/Infrastructure/Messaging/CustomerEventPayloads.cs`
- Create: `Q/Infrastructure/Messaging/QuotationsCustomerEventsProcessor.cs`
- Create: `Q/Infrastructure/Messaging/QuotationsCustomerEventsWorker.cs`
- Modify: `Q/Infrastructure/QuotationsInfrastructureExtensions.cs`, junto a los de Soporte
- Modify: `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`
- Test: `QT/UnitTests/CustomerEventPayloadsTests.cs`, `tests/Bootstrapper/Bootstrapper.UnitTests/CustomerTaxDataChangedEventParityTests.cs`

**Produces:** consumidor `quotations.customer-events`; `CustomerEventPayloads.TryReadTaxDataChanged(string json, out CustomerTaxDataChanged?)`
con `internal sealed record CustomerTaxDataChanged(Guid TenantId, Guid CustomerId)`.

El worker es copia de `QuotationsSupportEventsWorker`. El procesador sigue el spec §3.4:

```csharp
private async Task ProcessAsync(QuotationsClaimedMessage message, CancellationToken cancellationToken)
{
    List<Exception> pending = [];
    // … payload ilegible y empresa en eliminación: se registran y no entran al recorrido
    foreach (var id in ids)
    {
        try
        {
            // Un scope por borrador: su DbContext, su lectura del cliente y su guardado.
            await using var scope = scopeFactory.CreateAsyncScope();
            var applier = scope.ServiceProvider.GetRequiredService<CustomerTaxDataApplier>();
            if (await applier.ApplyAsync(changed.TenantId, id, message.Now, cancellationToken))
            {
                await scope.ServiceProvider.GetRequiredService<IQuotationsUnitOfWork>().SaveChangesAsync(cancellationToken);
            }
        }
        catch (QuotationsDomainException exception)
        {
            LogDraftSkipped(logger, exception, id.Value, changed.TenantId); // Error: reintentar daría lo mismo
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            pending.Add(exception);
        }
    }

    if (pending.Count > 0)
    {
        throw new AggregateException("Some drafts could not follow their customer; the message is retried.", pending);
    }

    await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
    await claims.MarkProcessedAsync(message, cancellationToken);
    await transaction.CommitAsync(cancellationToken);
}
```

Los logs llevan sólo ids. En el inventario la clasificación es `Claimed` y la evidencia dice que el efecto va en guardados aparte,
idempotentes y con `Version` como token, y que sólo la marca va en la transacción.

**Pruebas:** `ReadsTheContractPayload`, `AMalformedPayloadIsRejected` (`Theory`), `TheEventNameMatchesInBothModules`,
`TheEventNameIsTheOneInTheContract`, y `dotnet test tests/ArchitectureTests/ArchitectureTests` completa, que se pone roja si falta el
inventario.

Commit: `feat(quotations): consume customer tax data changes`

---

## Bloque 3 - De punta a punta, script y documentación

### Tarea 3.1: integración

**Files:**
- Test: `QT/IntegrationTests/QuotationsCustomerEventsConsumerTests.cs`
- Modify: `QT/IntegrationTests/QuotationsApiHarness.cs`, sólo el comentario de `UpdateCustomerRetentionAsync` que dice que una cotización
  creada no se entera: ahora no se entera **mientras no corra el consumidor**, y esos hosts no lo corren.

Molde: `QuotationsSupportEventsConsumerTests` (`DrainAsync`, `PendingAsync`). El cliente se edita por la API con
`UpdateCustomerRetentionAsync` y el lote se vacía a mano con el procesador.

**Pruebas:**
- `MarkingTheSurplusUpdatesTheStoredDraft` (CA-1, CA-7): el detalle y la lista dan el mismo total, una entrada `Edited` sin miembro, una
  auditoría y ningún mensaje pendiente.
- `ChangingTheWithholdingsUpdatesTheStoredDraft` (CA-2)
- `BecomingAnAgentAddsReteIca` (CA-2): se registra con `SetWithholdingAgentAsync` y se inserta el evento a mano, porque ese SQL no publica.
- `OwnBillingKeepsWhatTheAdvisorTyped` (CA-3)
- `AnEditedMunicipalPercentageIsKept` (CA-4)
- `SentVoidedDeletedAndProjectQuotationsAndOrdersStayTheSame` (CA-5)
- `TheLinesStayTheSame` (CA-6), con el precio del producto cambiado en el catálogo antes de vaciar el lote.
- `ProcessingTheEventTwiceChangesNothingTheSecondTime` (CA-8)
- `TwoChangesProcessedOutOfOrderEndInTheCurrentData` (CA-8)
- `AfterAMergeTheMovedDraftFollowsTheSurvivor` (CA-9)
- `AnOpenEditorGetsAConflictAfterTheSync`: el `PUT` con la versión anterior responde `412 concurrency.conflict`.
- `ADraftSavedMeanwhileIsRetriedAndTheOthersAreUpdated`: el choque se provoca con un interceptor de guardado que sube `version` por SQL
  una sola vez; se vence el reintento en `quotations.inbox_messages` y el segundo lote termina.
- `ADraftWhoseTotalDoesNotFitIsSkippedAndTheMessageEnds`
- `AnEventOfATenantBeingDeletedIsProcessedWithoutEffect`, con `TenantDeletionTestSupport`

Filtro: `QuotationsCustomerEventsConsumerTests`. Commit: `test(quotations): cover drafts following their customer end to end`

### Tarea 3.2: el script de los borradores viejos

**Files:**
- Create: `ops/2026-12-28-refresh-draft-customer-tax.sql`
- Test: `QT/IntegrationTests/QuotationsCustomerEventsConsumerTests.cs`

Encabezado como el de `ops/2026-10-30-repair-history-direction.sql`: qué hace, qué no hace, que se corre **después** de desplegar todas las
réplicas y que termina en `ROLLBACK`.

```sql
BEGIN;

CREATE TEMP TABLE draft_customers ON COMMIT DROP AS
SELECT q.tenant_id, q.client_id, count(*) AS drafts,
       count(*) FILTER (WHERE q.customer_vat_surplus <> c.vat_surplus) AS surplus_differs
  FROM quotations.quotations q
  JOIN customers.customers c ON c.tenant_id = q.tenant_id AND c.id = q.client_id
 WHERE q.status = 'Draft' AND q.sent_at IS NULL AND q.deleted_at IS NULL
   AND q.kind = 'Standard' AND q.project_stage IS NULL
 GROUP BY q.tenant_id, q.client_id;

SELECT count(*) AS clientes, sum(drafts) AS borradores, sum(surplus_differs) AS con_excedente_distinto FROM draft_customers;

INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts)
SELECT gen_random_uuid(), 'customers.customer.tax-data-changed.v1',
       jsonb_build_object('tenantId', tenant_id, 'customerId', client_id), client_id::text, now(), 0
  FROM draft_customers;

-- Cambia esta línea por COMMIT después de revisar los números.
ROLLBACK;
```

**Prueba:** `TheRefreshScriptFixesADraftThatWasAlreadyStale`: deja el borrador viejo borrando el evento del outbox, corre el archivo del
repo con `ROLLBACK` cambiado por `COMMIT`, vacía el lote y comprueba el total. Una segunda corrida no cambia la versión.

Nadie corre este script en producción sin el owner. Commit: `chore(ops): add the refresh of drafts with stale customer tax data`

### Tarea 3.3: documentación

**Files:**
- Modify: `README.md`, sección de cotizaciones: qué sigue al cliente y qué no, el 412 del editor abierto y el script.
- Modify: `.claude/rules/customers.md`: el evento sale de `CustomersUnitOfWork`; un `ExecuteUpdate` o SQL sobre `vat_surplus`,
  `customer_tax_rates` o `customer_withholding_agent_cities` se lo salta y tiene que publicarlo.
- Modify: `.claude/rules/quotations-pos-catalog.md`: el consumidor relee al cliente, guarda por borrador, conserva la foto de lo que no
  cambió y no recalcula descuentos.
- Modify: los comentarios de `Q/Domain/Quotation.cs` que dicen que la foto del cliente «sólo» se recopia en `ChangeClient`.

Comprobar con `git diff --cached` que las tildes están bien. Commit: `docs: document drafts following the customer tax data (901)`

## Cierre

Lo hace la sesión que cierra la rama, con `qcode-dev-ai:cerrar-rama`: revisión final de la rama, `.\scripts\test-feature.ps1` una vez y
merge a `develop`. En el comentario de cierre van la entrada nueva de `MultiReplicaInventory.cs`, que no hay migraciones y que falta la
decisión del owner sobre el script.

Para el frontend, sin contrato nuevo: el historial puede traer un `Edited` sin miembro, y un borrador abierto puede recibir 412 porque
cambió su cliente. Si su pantalla no recarga bien en ese caso, se crea la tarjeta `[frontend]`.
