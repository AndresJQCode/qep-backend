# 903 - Borradores con el precio y el impuesto vigentes del catálogo: plan de implementación

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development to implement this plan. En este repo se
> ejecuta **por bloques** (`CLAUDE.md`, «Ejecución de planes»): un implementador y una revisión por bloque, un commit por tarea, un
> gate por rama.

**Goal:** Cuando cambian el precio, el impuesto, las escalas o la lista de precios de un producto, las cotizaciones en borrador los
toman, se recalculan y se guardan solas.

**Architecture:** `CatalogUnitOfWork` detecta el cambio en el `ChangeTracker` y deja un evento en el outbox, en el mismo guardado. Un
worker nuevo de Quotations traduce cada evento a filas de una cola por borrador y después actualiza cada borrador en su propia
transacción, releyendo el catálogo.

**Tech Stack:** .NET 10, EF Core sobre PostgreSQL, xUnit v3, Testcontainers (Kiri en Windows).

**Spec:** `docs/superpowers/specs/2026-12-28-draft-quotation-live-prices-903-design.md`. El spec manda; este plan dice dónde y con qué
prueba. El código a imitar es el de 901 (`CustomerTaxDataChanges`, `CustomerTaxDataApplier`, `QuotationsCustomerEventsProcessor`).

## Global Constraints

- TDD: RED antes que GREEN, con la salida literal. Un RED de compilación se evidencia con el build, sin contenedores.
- Una sola migración, aditiva: crea `quotations.draft_catalog_refreshes`. Su `Up` no borra ni modifica datos.
- Sin contrato HTTP nuevo y sin referencias nuevas entre módulos. Si algo de esto parece necesario, para y dilo.
- No se tocan pedidos, POS, cotizaciones de proyecto ni el flete.
- Textos visibles en español colombiano. Códigos, eventos y enums en inglés, tal como los fija el spec.
- Los `.cs` se editan con la herramienta de edición, con rutas absolutas del worktree
  `C:\Users\andre\OneDrive\Documentos2\repositories\QCode\templates\qep\qep-backend-worktrees\draft-live-prices-903`.
- El implementador corre sólo pruebas filtradas, en primer plano; nunca `.\scripts\test-feature.ps1`, que lo corre quien cierra la rama.
- Cada commit termina, tras una línea en blanco, con la línea `Session:` que pase quien lanza. Sin `Co-Authored-By`.
- `docs/estado.md` no se toca en la rama.

## Review Focus

1. **Guardar un producto sin cambiar nada** (o que Shopify reenvíe lo mismo): espera que ningún borrador cambie de `version`. → 1.1 y 2.4.
2. **Cambian el precio dos veces seguidas, la segunda mientras se actualiza el borrador:** espera quedar con el último. → 2.2 y 3.1.
3. **Un tenant cambia el IVA con miles de borradores y otro cambia un precio:** espera que el segundo no haga fila detrás. → 2.2.
4. **Desactivan un producto o le quitan el precio en dólares:** espera que la línea conserve lo que tenía, no 0. → 2.1.
5. **El total cambió solo:** el asesor espera leer en el historial qué precio cambió y de cuánto a cuánto. → 2.3.

## Comandos

Abreviaturas: `K/X` = `src/Modules/Catalog/Modules.Catalog.X`, `Q/X` = `src/Modules/Quotations/Modules.Quotations.X`,
`KT/X` = `tests/Modules/Catalog/Modules.Catalog.X`, `QT/X` = `tests/Modules/Quotations/Modules.Quotations.X`.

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

## Bloque 1 - Catalog publica el cambio

### Tarea 1.1: detectar el cambio

**Files:**
- Modify: `K/Application/CatalogIntegrationEvents.cs`
- Create: `K/Infrastructure/Persistence/CatalogPricingChanges.cs`
- Test: `KT/UnitTests/CatalogPricingChangesTests.cs`

**Produces:**

```csharp
// CatalogIntegrationEvents
public const string PricingChanged = "catalog.pricing.changed.v1";

internal static class CatalogPricingChanges
{
    public const int MaxVariantsPerMessage = 500;

    /// <summary>Los mensajes de un guardado; vacío si nada que fije el precio o el impuesto de una línea cambió.</summary>
    public static IReadOnlyList<CatalogOutboxMessage> Collect(ChangeTracker changeTracker, DateTimeOffset occurredAt);
}
```

Reglas (spec §2.2 y §3.1):

- Cuentan sólo las propiedades cuyo valor original difiere del actual. Lo que sea de un producto o variante `Added`, o de uno
  `Deleted`, no cuenta.
- Variante: `ProductPrice` y `PriceListOverride` (agregado, quitado o con otro `Amount`), `ProductVariant.PackagingUnits`,
  `IsActive` de `false` a `true` en la variante o en el producto, `Product.TaxRateId`. Los dos últimos, si son del producto, dan
  todas sus variantes guardadas.
- `PriceScale`: por variante, el conjunto original (`Deleted`, `Unchanged` y `Modified` con `OriginalValues`) contra el actual
  (`Added`, `Unchanged` y `Modified`), por `FromUnit`, `ToUnit`, `Discount`, `Restriction`, `Multiple` y `AllowGrouping`.
- Tenant: `TaxRate.Percentage`, `PriceList.AdjustmentPercent`, y `ChannelPriceList` del canal `Quotations` agregada, cambiada o
  quitada. Si hay uno de éstos, sale un solo mensaje con `variantIds: null` por tenant.
- Los ids van sin repetir, ordenados y en grupos de `MaxVariantsPerMessage`. Payload con un record privado
  `(Guid tenantId, IReadOnlyList<Guid>? variantIds)`; `variantIds` nulo se escribe explícito. `CorrelationId`: el id del tenant.

**Pruebas**, con un contexto que no abre conexión, `Attach` y los métodos del agregado:
- `ChangingAPricePublishesTheVariant`: fija el nombre literal del evento y las claves exactas del payload.
- `AddingOrRemovingACurrencyPublishesTheVariant`
- `RecreatingTheSameScalesPublishesNothing` y `ChangingAScalePublishesTheVariant` (una fila por propiedad)
- `ChangingThePackagingUnitsPublishesTheVariant`
- `AssigningAnotherTaxRatePublishesEveryVariant` y `RemovingTheTaxRatePublishesEveryVariant`
- `ReactivatingPublishes` y `DeactivatingPublishesNothing`, para producto y variante
- `ChangingAnOverridePublishesTheVariant`
- `ChangingARatePercentagePublishesTheTenant`, `ChangingAListAdjustmentPublishesTheTenant`,
  `ChangingTheQuotationsChannelPublishesTheTenant`, `ChangingAnotherChannelPublishesNothing`
- `ATenantChangeReplacesTheVariantOnes`
- `ANewProductPublishesNothing`, `RenamingPublishesNothing`, `ChangingTheCostPublishesNothing`
- `ActivatingAndDeactivatingInTheSameSavePublishesNothing`: es lo que hace `ExternalProductWriter` con un producto inactivo.
- `SplitsTheVariantsInMessagesOf500`

Filtro: `CatalogPricingChangesTests`. Commit: `feat(catalog): detect pricing and tax changes`

### Tarea 1.2: publicarlo en cada guardado

**Files:**
- Modify: `K/Infrastructure/Persistence/CatalogUnitOfWork.cs`
- Test: `KT/IntegrationTests/CatalogPricingChangedEventTests.cs`

`SaveChangesAsync` agrega los mensajes a `dbContext.Outbox` como primera línea del `try`, después de `StampChangedOptions()`, con
`clock.UtcNow`. Un comentario dice por qué vive aquí y no en cada handler (spec §3.1).

**Pruebas**, contando filas de `platform.outbox_messages` por `event_name` y tenant:
- `UpdatingAPricePublishesTheEvent` y `SavingTheProductUnchangedPublishesNothing`
- `ImportingPublishesOnlyTheChangedVariants`
- `CopyingScalesPublishesTheTargets`
- `AnExternalUpdatePublishesTheVariant` (el camino de Shopify y Compras)
- `UpdatingTheTaxRatePublishesTheTenant`
- `UpdatingTheListOrItsOverridesPublishes`
- `AssigningTheQuotationsChannelPublishesTheTenant`
- `ARejectedUpdatePublishesNothing`: el PUT responde 412 y no queda ninguna fila.

Filtro: `CatalogPricingChangedEventTests`. Al final del bloque corre también `ProductPricingApiTests`, `PriceListApiTests` y
`ProductImportAtomicityApiTests`, que pasan por los caminos tocados.
Commit: `feat(catalog): publish pricing changes to the outbox`

---

## Bloque 2 - Quotations actualiza los borradores

### Tarea 2.1: la regla en el agregado

**Files:**
- Create: `Q/Domain/CatalogPricingSync.cs`
- Modify: `Q/Domain/Quotation.cs`, `Q/Domain/QuotationItem.cs`
- Modify: los usos de `FollowsCustomerTaxData`: `Q/Application/CustomerTaxDataApplier.cs`, `Q/Application/IQuotationRepository.cs`,
  `QT/UnitTests/QuotationCustomerTaxSyncTests.cs`, `QT/UnitTests/QuotationsTestDoubles.cs`
- Test: `QT/UnitTests/QuotationCatalogPricingTests.cs`

**Produces:**

```csharp
/// <summary>El precio de lista, sin redondear, y la tasa vigentes de una variante en la moneda del documento.</summary>
public sealed record CatalogLinePrice(decimal UnitPrice, decimal TaxPercentage);

/// <summary>Cómo estaba y cómo quedó una línea, para el historial.</summary>
public sealed record CatalogLineChange(
    string Name, decimal OldPrice, decimal NewPrice, decimal OldTax, decimal NewTax, decimal OldDiscount, decimal NewDiscount);

public sealed record CatalogPricingSync(decimal OldTotal, decimal NewTotal, IReadOnlyList<CatalogLineChange> Lines);

// Quotation
public bool FollowsLiveData { get; }   // antes FollowsCustomerTaxData, misma condición
public void RepriceFromCatalog(IReadOnlyDictionary<Guid, CatalogLinePrice> prices, DateTimeOffset at);
```

Reglas: `RepriceFromCatalog` no hace nada si `FollowsLiveData` es falso, usa `QuotationItem.Reprice` y conserva las líneas que no están en
el diccionario. No cambia `Version`: eso lo decide el applier con la comparación. Se corrige el comentario de `UnitPrice` que dice que la
foto no se recalcula: en un borrador sí, desde que sale no.

**Pruebas:**
- `RepricesTheLineAndTheTotals`, `FollowsTheTaxRate`, `ATaxRateOfZeroLeavesTheLineExempt`
- `ALineWithoutACatalogPriceKeepsItsPriceAndTax`
- `RoundsOnceWithTheCurrentRule`
- `ACompanyThatDoesNotChargeVatKeepsAnEffectiveTaxOfZero`: la tasa del producto sí se guarda.
- `TheFreightIsUntouched`
- `OnlyALiveDraftIsRepriced`: enviada, convertida, anulada, vencida, eliminada y de proyecto.

Filtro: `QuotationCatalogPricingTests|FullyQualifiedName~QuotationCustomerTaxSyncTests`.
Commit: `feat(quotations): reprice live drafts from the catalog`

### Tarea 2.2: la cola por borrador

**Files:**
- Create: `Q/Application/IDraftCatalogRefreshQueue.cs`
- Create: `Q/Infrastructure/Persistence/DraftCatalogRefreshRow.cs`, `Q/Infrastructure/Persistence/DraftCatalogRefreshQueue.cs`
- Create: migración `AddDraftCatalogRefreshes` en `Q/Infrastructure/Persistence/Migrations`
- Modify: `Q/Infrastructure/Persistence/QuotationsDbContext.cs`, `Q/Infrastructure/Persistence/QuotationsTenantDataPurger.cs`,
  `Q/Infrastructure/QuotationsInfrastructureExtensions.cs`
- Test: `QT/IntegrationTests/DraftCatalogRefreshQueueTests.cs` y `QuotationsTenantDataPurgerTests.cs` (el caso de purga)

**Produces:**

```csharp
public sealed record DraftCatalogRefresh(Guid QuotationId, Guid TenantId, DateTimeOffset RequestedAt, int Attempts);

public interface IDraftCatalogRefreshQueue
{
    /// <summary>Encola los borradores vivos del tenant con alguna de esas variantes; null, todos.</summary>
    Task<int> EnqueueAsync(Guid tenantId, IReadOnlyList<Guid>? variantIds, DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>Las vencidas, sin tomarlas: máximo 10 por tenant y 50 en total.</summary>
    Task<IReadOnlyList<DraftCatalogRefresh>> ListDueAsync(DateTimeOffset at, CancellationToken cancellationToken);

    /// <summary>Toma y borra la fila en la transacción abierta; false si otro la tiene o ya no está.</summary>
    Task<bool> TryTakeAsync(Guid quotationId, CancellationToken cancellationToken);

    Task RescheduleAsync(DraftCatalogRefresh failed, DateTimeOffset nextAttemptAt, CancellationToken cancellationToken);
}
```

- Columnas: `quotation_id` uuid PK, `tenant_id` uuid, `requested_at` y `next_attempt_at` timestamptz, `attempts` int. Índice por
  `next_attempt_at`. Sin FK (spec §3.2).
- `EnqueueAsync` es un solo `INSERT … SELECT … ORDER BY q.id ON CONFLICT (quotation_id) DO UPDATE` que pone `requested_at` y
  `next_attempt_at` en `at` y `attempts` en 0. El filtro repite `FollowsLiveData`; un comentario en cada lado nombra al otro.
- `RescheduleAsync` suma un intento, y sólo si `requested_at` sigue siendo el que leyó: un cambio que llegó después no se retrasa.
- La migración se genera con el factory de diseño, sin `--startup-project`:

```powershell
dotnet ef migrations add AddDraftCatalogRefreshes --project src/Modules/Quotations/Modules.Quotations.Infrastructure --context QuotationsDbContext -o Persistence/Migrations
```

**Pruebas:**
- `EnqueuesOnlyTheLiveDraftsWithThoseVariants`, `ANullListEnqueuesEveryLiveDraftOfTheTenant`
- `EnqueuingTwiceKeepsOneRowAndResetsTheAttempts`
- `ABusyTenantDoesNotFillTheBatch`: 60 filas de un tenant y 1 de otro; el lote trae la del otro.
- `TwoWorkersDoNotTakeTheSameRow`
- `ARollbackLeavesTheRow`
- `AChangeDuringTheRefreshIsQueuedAgain`: con la fila tomada, otro `EnqueueAsync` espera y, tras el commit, la fila existe.
- `ALateRescheduleDoesNotDelayANewChange`
- `PurgingTheTenantDeletesItsRows`

Filtro: `DraftCatalogRefreshQueueTests`, más el nombre del caso de purga.
Commit: `feat(quotations): queue the drafts a catalog change touches`

### Tarea 2.3: el texto del historial

**Files:**
- Create: `Q/Application/CatalogPricingHistory.cs`
- Test: `QT/UnitTests/CatalogPricingHistoryTests.cs`

**Produces:** `internal static class CatalogPricingHistory { public static string Describe(CatalogPricingSync sync, <formato regional>); }`,
con el mismo parámetro de formato que use el historial de 901 y con `HistoryFormat`.

Reglas (spec §3.5): el total va primero; por línea, sólo lo que cambió (`precio A → B`, `IVA A % → B %`, `descuento A % → B %`). Se agregan
líneas mientras quepan en `QuotationChangeSummary.MaxLength` con su cierre «y N productos más.». Si el total no cambió, empieza en las
líneas.

**Pruebas:** `NamesTheTotalFirst`, `NamesOnlyWhatChanged`, `CutsWholeLinesAndCountsTheRest`, `AVeryLongNameStillFits`,
`WithoutATotalChangeItListsTheLines`.

Filtro: `CatalogPricingHistoryTests`. Commit: `feat(quotations): describe catalog changes in the history`

### Tarea 2.4: actualizar un borrador

**Files:**
- Create: `Q/Application/CatalogPricingApplier.cs`
- Modify: `src/Bootstrapper/Registration/QuotationsRegistration.cs`, junto a `CustomerTaxDataApplier`
- Test: `QT/UnitTests/CatalogPricingApplierTests.cs`

**Produces:**

```csharp
public sealed class CatalogPricingApplier
{
    public const string AuditAction = "quotation.quotation.catalog_pricing_synced";

    /// <summary>true si el borrador cambió y hay que guardarlo.</summary>
    public Task<bool> ApplyAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken);
}
```

El orden es el de spec §3.3, sin saltos: bloquear, releer, foto, `UsePriceRounding`, `FindManyAsync`, `RepriceFromCatalog`,
`QuotationPricingRecalculation`, comparar, y sólo si cambió `EnsureAmountsFit`, `Touch`, historial y auditoría. No usa
`QuotationProductPricingResolver`, que lanza con un producto inactivo o sin precio. La comparación mira por línea precio, tasa del
producto, tasa efectiva y descuento, y los totales; no `UpdatedAt`, que el recálculo mueve siempre.

**Pruebas:**
- `APriceChangeUpdatesTheDraftWithHistoryAndAudit`: `Version + 1`, sin miembro.
- `NothingChangedLeavesTheDraftUntouched`: ni `Version` ni historial ni auditoría.
- `AScaleChangeUpdatesTheDiscount` y `TheMinimumPurchaseIsReapplied`
- `ARetailDraftFollowsThePriceWithoutAScale`
- `AnInactiveProductKeepsItsPrice`, `AMissingCurrencyKeepsItsPrice`, `AMissingVariantKeepsItsPrice`
- `MatchesWhatANewLineWouldCost`: el precio y la tasa son los de una línea recién agregada.
- `ADraftThatIsNoLongerLiveIsSkipped`
- `ATotalThatDoesNotFitThrowsWithoutHistory`

Filtro: `CatalogPricingApplierTests`. Commit: `feat(quotations): refresh a draft from the catalog`

### Tarea 2.5: el consumidor y el worker

**Files:**
- Modify: `Q/Application/QuotationsSubscribedEvents.cs`
- Create, en `Q/Infrastructure/Messaging/`: `CatalogEventPayloads.cs`, `QuotationsCatalogEventsProcessor.cs`,
  `DraftCatalogRefreshProcessor.cs`, `QuotationsCatalogEventsWorker.cs`
- Modify: `Q/Infrastructure/QuotationsInfrastructureExtensions.cs`
- Modify: `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs`
- Test: `tests/Bootstrapper/Bootstrapper.UnitTests/CatalogPricingChangedEventParityTests.cs`, `QT/IntegrationTests/DraftCatalogRefreshProcessorTests.cs`

Reglas:

- `QuotationsCatalogEventsProcessor`: `ClaimedOutboxConsumer`, consumidor `quotations.catalog-events`. Sólo llama a `EnqueueAsync`, en la
  transacción del mensaje. Con el tenant en eliminación, procesa sin efecto.
- `DraftCatalogRefreshProcessor`: por cada fila de `ListDueAsync`, un scope y una transacción: `TryTakeAsync`, `ApplyAsync`, guardar si
  cambió y commit. `QuotationsDomainException`: scope nuevo, borra la fila sin guardar el borrador y registra `Error`. Cualquier otra:
  rollback y `RescheduleAsync` a 5 s, 30 s o 5 min; `Error` desde el tercer intento. Tenant en eliminación: descarta la fila.
- `QuotationsCatalogEventsWorker`: un tick expande y después actualiza un lote; devuelve `true` si cualquiera puede tener más.
  Timbre: `DoorbellQueues.Outbox`, como el worker de 901.
- El inventario lo declara `Claimed`, nombrando las dos tomas: la del mensaje y la de `FOR UPDATE SKIP LOCKED`.

**Pruebas:**
- `TheEventNameAndPayloadMatchCatalog` (paridad)
- `OneFailingDraftDoesNotStopTheOthers` y `AFailedDraftIsRetriedLater`
- `ADraftThatDoesNotFitLeavesTheQueueUnchanged`: el borrador queda igual y la fila sale.
- `ATenantBeingDeletedIsDiscarded`

Filtros: `CatalogPricingChangedEventParityTests`, `DraftCatalogRefreshProcessorTests` y el proyecto de arquitectura.
Commit: `feat(quotations): follow catalog pricing changes in drafts`

---

## Bloque 3 - De punta a punta, script y documentación

### Tarea 3.1: de punta a punta

**Files:** Test: `QT/IntegrationTests/QuotationsCatalogEventsConsumerTests.cs`, con `SharedQuotationsHost`. El catálogo se edita por la
API y los dos procesadores se vacían a mano, como en `QuotationsCustomerEventsConsumerTests`.

**Pruebas:**
- `ChangingThePriceUpdatesTheStoredDraft` (CA-1, CA-7)
- `ChangingTheProductTaxUpdatesTheStoredDraft` y `ChangingTheRatePercentageUpdatesTheStoredDraft` (CA-2)
- `ChangingTheListTheOverrideOrTheChannelUpdatesTheStoredDraft` (CA-3)
- `ChangingAScaleUpdatesTheStoredDraft` (CA-4)
- `AnImportUpdatesTheStoredDraft` y `AnExternalUpdateUpdatesTheStoredDraft` (CA-5)
- `DeactivatingKeepsThePriceAndReactivatingFollowsAgain` (CA-6)
- `SavingTheProductUnchangedKeepsTheVersion` (CA-8)
- `SentAndConvertedQuotationsAndOrdersAreUntouched` (CA-9)
- `ManyChangesInARowUpdateTheDraftOnce`
- `TheAdvisorWithTheOldVersionGets412`
- `ThePdfIsRenderedAgainAfterTheChange`

Si alguna pasa sin código nuevo, se comprueba rompiendo a mano la línea que cubre y deshaciendo con Edit. Al final del bloque corre
también `QuotationsCustomerEventsConsumerTests` completa.
Filtro: `QuotationsCatalogEventsConsumerTests`. Commit: `test(quotations): cover drafts following the catalog end to end`

### Tarea 3.2: script de borradores viejos

**Files:** Create: `ops/2026-12-28-refresh-draft-catalog-prices.sql`, con la forma de `ops/2026-12-28-refresh-draft-customer-tax.sql`.

- Tabla temporal con un tenant por fila y sus borradores vivos; vista previa con tenants, borradores y el máximo por tenant.
- Un `INSERT` en `platform.outbox_messages` por tenant, con `variantIds` en `null` explícito.
- El encabezado dice qué hace, qué no hace, que va **después** de desplegar todas las réplicas y que `COMMIT` en producción lo decide el
  owner. Termina en `ROLLBACK`.

**Prueba:** `TheBackfillScriptRefreshesAStaleDraft`, en la clase de 3.1: corre el archivo con la última línea cambiada por `COMMIT`, vacía
los procesadores y comprueba el borrador. Commit: `chore(ops): refresh drafts with stale catalog prices`

### Tarea 3.3: documentación

**Files:**
- Modify: `README.md`: sección nueva «Los borradores siguen el precio y el impuesto del catálogo», después de la de 901. En la de 901 se
  corrige la frase que dice que el precio, el descuento y la tasa de las líneas no se tocan: no los toca **ese** evento.
- Modify: `.claude/rules/quotations-pos-catalog.md`: un camino nuevo que cambie precio o impuesto debe pasar por `CatalogUnitOfWork`; una
  propiedad nueva que influya en el precio va en `CatalogPricingChanges`; el redondeo se aplica antes de fijar precios.

Commit: `docs: document drafts following the catalog (903)`

---

## Cierre

Lo hace quien coordina, con `qcode-dev-ai:cerrar-rama`:

- Revisión final de toda la rama por un subagente de sólo lectura, con el spec y el Review Focus.
- `.\scripts\test-feature.ps1` una vez, leyendo sus avisos.
- Informar que el `Up` de `AddDraftCatalogRefreshes` sólo crea una tabla y un índice.
- Nombrar en el comentario de cierre el cambio de `MultiReplicaInventory.cs`, la migración y los riesgos R1 y R2.
- Decisión del owner: correr el script de 3.2 con `COMMIT` en producción (spec §6).
- Aviso al frontend, sin contrato nuevo: entradas `Edited` sin miembro y `412` más frecuentes mientras se edita un borrador.
