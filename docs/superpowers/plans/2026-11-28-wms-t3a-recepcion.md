# WMS T3a · Receiving against the purchase order — backend · Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: superpowers:executing-plans (or subagent-driven-development). **The rules in the
> `qep` workspace `CLAUDE.md` («Presupuesto de pruebas y ejecución de planes») override the skill:** exactly **three blocks (A, B,
> C), one Sonnet implementer per block, run one after the other** (B starts only after A is committed, C after B). One read-only
> review per block, and one strong review of the whole branch at the end. Every task keeps its own commit. Steps use checkbox
> (`- [ ]`) syntax.

**Goal:** A purchase order is received in the WMS by counting deltas from several phones, confirming into the ledger (expected →
`(REC, Received)`, over / unexpected → `(REC, Quarantine)`, damaged → `(REC, Damaged)`), with receiving incidents the supervisor
resolves; closing the inbound document publishes `wms.inbound.closed.v1`, and Purchases marks the order `Received` on its own. All of
it behind a per-tenant switch that ships off.

**Architecture:** A new domain area `Inbound` (already declared in `WmsLayerTests.cs:122`, allowed to see `Inventory` and
`Warehousing`, **not** `Control`) holds `WmsSettings`, `InboundDocument`, `Receipt`, `ReceiptCount` and the pure allocator of spec
§6.3. `Application` joins it with incidents (`Control`) and the ledger. The WMS reads purchase orders through a port
(`IWmsPurchaseOrderReader`, adapter in Bootstrapper); Purchases reads the switch through its own port (`IReceivingModeReader`,
adapter in Bootstrapper) and consumes the close event through its inbox. No module references another module.

**Tech Stack:** .NET 10, minimal APIs, EF Core 10 + Npgsql (PostgreSQL 18), FluentValidation, xUnit v3, Testcontainers.PostgreSql.

**Spec:** [`docs/superpowers/specs/2026-11-28-wms-t3a-recepcion-design.md`](../specs/2026-11-28-wms-t3a-recepcion-design.md),
approved by the owner on 2026-11-28. **§12 (Fable review) and §10b override earlier sections** wherever they disagree; this plan
already applies them, and cites the spec as §n. Read the whole spec before your block.

**Out of scope (spec §2):** a route to switch receiving on (T4), `Putaway` tasks (T4), handling units (T3b), serial capture (T3b:
a serial variant is rejected), `PartiallyReceived`, backorders, configurable tolerance, notifying the wholesaler, `docs/estado.md`.

---

## Global Constraints

- **Worktree and branch:** `C:\Users\andre\OneDrive\Documentos2\repositories\QCode\templates\qep\qep-backend-worktrees\wms-t3-recepcion`,
  branch `feature/wms-t3-receiving`. Run `git branch --show-current` **right before each commit**; never commit on `main` or `develop`.
- **No push, no merge.** `docs/estado.md` is not touched on this branch.
- **Blocks:** A (model, persistence, ports), B (receiving flows and HTTP), C (Purchases). One Sonnet implementer per block; tasks of a
  block run in order (they chain on the same files). One read-only review per block; a strong review of the whole branch at the end.
- **TDD, RED before GREEN, with literal evidence of both in the block report.** When the expected RED is a compile error, the
  evidence is the `dotnet build` output and **no containers are started**. A test that pins behavior the code already has (Task C3)
  says so and its evidence is the passing run.
- **Integration runs:** while iterating, filter by test name: `--filter "FullyQualifiedName~<TestName>"`, never by class. Each
  integration class touched by a block runs **whole, once, at the end of that block**, one class at a time, in the foreground, with
  `-- xUnit.MaxParallelThreads=4`. **Never two integration runs at once:** before each run,
  `Get-Process testhost, dotnet -ErrorAction SilentlyContinue`; if one is running and you did not start it, wait — never stop a
  process you did not start. Integration runs need `$env:Seed__Enabled = "false"` (rule `pruebas-y-entorno-local`).
- **The agent never runs `.\scripts\test-feature.ps1` nor `.\scripts\run-all-tests.ps1`.** The owner does.
- `Api.exe` running locks the build: if `dotnet build` fails with a locked file, report it; do not stop the process.
- **Commits:** conventional, in English, written to a UTF-8 file and committed with `git commit -F <file>`, ending with exactly:
  ```
  Session: WMS T3 recepción contra orden de compra
  Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>
  ```
- **Do not invent** fields, routes, codes or permissions beyond the spec and this plan. Anything missing is reported as an owner
  decision, not implemented.
- **No HTTP status by hand in a handler.** New codes go in `WmsErrorCodes` / `PurchasesErrorCodes`; `WmsDomainException` and
  `PurchasesDomainException` already map to 422, `ResourceNotFoundException` to 404, `ResourceConflictException` to 409
  (`src/Api/ApiExceptionHandler.cs:180-200`). Extra problem fields go through `IHasProblemExtensions` (precedent
  `TaskLeaseLostException`).
- **No new permission.** `wms.receipt.perform`, `wms.document.read` and `wms.discrepancy.resolve` already have their constant and
  policy (`QepServiceCollectionExtensions.cs:5530-5555`). Every handler revalidates tenant and permission with
  `WmsAuthorization.EnsureAsync(..., ownerId, warehouseId, ct)`; another tenant is **403, never 404**.
- **Handlers are registered by hand** in `src/Bootstrapper/QepServiceCollectionExtensions.cs` next to the incident handlers
  (`:1405-1417`); `CompositionRootTests` catches a missing one.
- **Migrations are expand-only** and generated with
  `dotnet ef migrations add <Name> --project src/Modules/Wms/Modules.Wms.Infrastructure --context WmsDbContext -o Persistence/Migrations`.
- **Ledger rules (rule `wms`):** one `IInventoryLedger.PostAsync` per transaction; handlers that write to it open
  `await using var tx = await unitOfWork.BeginTransactionAsync(ct)`; IK/SK handlers call `IOperationReceipts.Record(dto)` **before**
  `SaveChangesAsync`.
- **Lock order of every receiving path** (§12 B2, «al criterio del constructor» for the rest), outermost first:
  `incident` (try, existing in `resolve`) → `inbound-source` / inbound document → receipt row (`FOR UPDATE`) →
  `inventory-document:PurchaseOrder:{id:N}` (the applier's key, `InventoryEventApplier.cs:46`) → `incident-seq` (numbering) → lots →
  balances (ledger). A path may skip levels, never reorder them.
- Quantities of Purchases and count deltas are in the profile's base unit (§10b.10): no presentation conversion in T3a.
- Text a person reads (exception messages, notes) in Colombian Spanish, *tuteo*. Contract names (codes, enum names) as they are.
- Every DTO field added for the screen carries a one-line comment saying why (BFF rule of the repo `CLAUDE.md`).

## Review Focus

1. **A count racing a confirm** (two phones keep counting while the supervisor confirms): every count ends either summed into the
   confirmed receipt or as one `LateCount`, never both and never lost. Test in Task B3:
   `ACountRacingAConfirmEndsInTheReceiptOrInALateCountExactlyOnce`.
2. **The offline queue replays a count after the receipt was confirmed** (same `Idempotency-Key`): the original 200 comes back and
   no `LateCount` appears. Test in Task B3: `AReplayedCountAfterConfirmReturnsTheOriginalResponse`.
3. **The same variant on two lines of the order, and two lots on one line:** what is counted for line 1 never fills line 2, and the
   split is the same on every run. Test in Task A2: `ACountForOneLineNeverFillsAnotherLineOfTheSameVariant`.
4. **Negative corrections on a `Damaged` or `lotUnknown` key** (the operator scanned 3 damaged, then −1): the incidents add up to
   the net, never to the gross. Test in Task A2: `NegativeCorrectionsShrinkTheDamagedIncidentsToTheNet`.
5. **The dock is blocked or being counted when the supervisor confirms:** 422 `wms.location.blocked` / `wms.location.counting`, nothing
   is written (receipt still `Counting`, no incident, no stock row), and a later confirm works. Test in Task B3:
   `AConfirmOnABlockedDockChangesNothingAndCanBeRetried`.

---

## Owner authorization required before merge

`CLAUDE.md` (2026-11-25): each item needs the owner's explicit authorization **before the merge**; a green test is not one, and
approving one does not approve the others.

| # | Change | Kind | Task |
| --- | --- | --- | --- |
| 1 | New Bootstrapper adapter WMS → Purchases (`WmsPurchaseOrderReader`, over `IPurchaseOrderRepository` and `IPurchasesSupplierLookup`) | Cross-module reference | A5 |
| 2 | New Bootstrapper adapter Purchases → WMS (`PurchasesReceivingModeReader`, raw SQL over `wms.settings` by column name) | Cross-module reference | C1 |
| 3 | Purchases consumes `wms.inbound.closed.v1` (new consumer `purchases.wms-inbound-events`, new worker) | Cross-module event | C2 |
| 4 | `allowedActions` of Purchases loses `receive` when the switch is on (§12 I10) and manual receive answers 422 `purchases.order.receive_by_wms` | HTTP contract of Purchases | C1 |
| 5 | The new WMS routes and codes of spec §7 and §12 (already approved with the spec) | HTTP contract | B1–B5 |
| 6 | `resolve` body gains `lotCode`, `expiresOn` (changes the `request_hash` of in-flight retries during the rollout, accepted in §12) | HTTP contract | B5 |
| 7 | `IncidentDto` gains `inboundDocumentId`, `receiptId`, `hasEvidence` (additive) | HTTP contract | B5 |
| 8 | New `IPurchaseOrderRepository.SearchReceivableAsync` in Purchases (read only) | Purchases port | A5 |
| 9 | `MultiReplicaInventory` gains the new Purchases worker and `PurchasesMetrics` | Architecture inventory | C2 |
| 10 | Every agent decision at the end of this plan | Behavior | — |

`WmsLayerTests` is **not** expected to change. If any architecture test asks for a change, stop and report it as a deviation.

### Rollout

One expand-only migration (`AddInboundReceiving`): new tables, three nullable columns on `incidents`, CHECKs that only admit more
values, and a backfill of `warehouses.receiving_dock_id`. An old pod keeps working against it. With the switch off (§12 B1) no row of
a new incident type is written, so an old pod never reads one. T4 must filter incident types the build does not know (§12 minor).

---

## Block A — Model, persistence and ports

### Task A1: The `Inbound` domain: settings, document, receipt and counts

**Files:**
- Create: `src/Modules/Wms/Modules.Wms.Domain/Inbound/WmsSettings.cs`, `InboundSourceTypes.cs`, `InboundDocumentStatus.cs`,
  `InboundDocument.cs`, `InboundDocumentLine.cs`, `ReceiptStatus.cs`, `Receipt.cs`, `ReceiptCondition.cs`, `ReceiptCount.cs`,
  `ReceiptTally.cs`
- Modify: `src/Modules/Wms/Modules.Wms.Domain/WmsErrorCodes.cs` (all new codes of the branch, so later tasks only consume them)
- Test: `tests/Modules/Wms/Modules.Wms.UnitTests/Inbound/InboundDocumentTests.cs`, `.../Inbound/ReceiptTests.cs`

**Interfaces:**
- Consumes: `WmsDomainException(string code, string message)`, `WmsErrorCodes.DocumentInvalidTransition`,
  `WmsErrorCodes.IncidentEvidenceInvalid`, `Incident.MaxEvidence` is **not** visible from `Inbound` (area rule): use a local
  `ReceiptCount.MaxPhotos = 5`.
- Produces (namespace `Modules.Wms.Domain.Inbound`):
  - `WmsSettings { Guid TenantId; bool ReceivingEnabled; long Version; DateTimeOffset UpdatedAt; static WmsSettings Create(Guid tenantId, DateTimeOffset now) }`
    (`ReceivingEnabled = false`; no method turns it on in T3a, §5.1).
  - `InboundSourceTypes.PurchaseOrder = "PurchaseOrder"`; `InboundDocumentStatus { Open, Closed }`; `ReceiptStatus { Counting, Confirmed, Discarded }`;
    `ReceiptCondition { Good, Damaged }`.
  - `record InboundLineSnapshot(Guid SourceLineId, Guid? VariantId, string Code, string Name, decimal ExpectedQty)`.
  - `InboundDocument`: `Id, TenantId, OwnerId (Guid), WarehouseId (Guid), SourceType, SourceId, SourceNumber, SupplierName, Status,
    OpenedBy, OpenedAt, ClosedBy?, ClosedAt?, Version, IReadOnlyList<InboundDocumentLine> Lines`;
    `static InboundDocument Open(Guid tenantId, Guid ownerId, Guid warehouseId, string sourceType, Guid sourceId, string sourceNumber, string supplierName, IReadOnlyList<InboundLineSnapshot> lines, Guid openedBy, DateTimeOffset now)`;
    `void RefreshVariants(IReadOnlyDictionary<Guid, Guid> variantBySourceLine)`; `void EnsureOpen()`;
    `void Close(Guid closedBy, DateTimeOffset now)`; `bool NothingArrived`; `IReadOnlyList<InboundShortfall> Shortfalls()`;
    `void AddReceived(Guid sourceLineId, decimal qty)`, `AddQuarantined(Guid sourceLineId, decimal qty)`, `AddDamaged(Guid sourceLineId, decimal qty)`,
    `MoveQuarantinedToReceived(Guid sourceLineId, decimal qty)`, `RemoveQuarantined(Guid sourceLineId, decimal qty)`,
    `RemoveDamaged(Guid sourceLineId, decimal qty)`, `void Touch()` (bumps `Version` once per transaction that changed quantities).
  - `InboundDocumentLine`: `Id, SourceLineId, VariantId?, Code, Name, ExpectedQty, ReceivedQty, QuarantinedQty, DamagedQty, Position`;
    `decimal Remaining => Math.Max(0, ExpectedQty - ReceivedQty)` (§6.3: quarantine is not received);
    `decimal ShortfallQty => Math.Max(0, ExpectedQty - ReceivedQty - DamagedQty)` (§12 Q1).
  - `record InboundShortfall(Guid SourceLineId, Guid? VariantId, string Code, decimal ExpectedQty, decimal ArrivedQty, decimal ShortfallQty)`
    with `ArrivedQty = ReceivedQty + DamagedQty`.
  - `Receipt`: `Id, TenantId, InboundDocumentId, Status, StartedBy, StartedAt, ConfirmedBy?, ConfirmedAt?, Version`;
    `static Receipt Start(Guid tenantId, Guid inboundDocumentId, Guid startedBy, DateTimeOffset now)`; `void Confirm(Guid by, DateTimeOffset now)`;
    `void Discard(DateTimeOffset now)`. Both throw `wms.receipt.not_counting` outside `Counting` and bump `Version`; **counting does not** (§12 I7).
  - `record ReceiptCountKey(Guid VariantId, Guid? SourceLineId, string? LotCode, DateOnly? ExpiresOn, ReceiptCondition Condition, bool LotUnknown)`.
  - `record ReceiptCountInput(Guid VariantId, Guid? SourceLineId, decimal Delta, string? LotCode, DateOnly? ExpiresOn, ReceiptCondition Condition, bool LotUnknown, IReadOnlyList<Guid> PhotoFileIds, string? RawCode, string? DeviceId, DateTimeOffset CountedAt)`.
  - `ReceiptCount`: `Id (v7), TenantId, ReceiptId, VariantId, SourceLineId?, LotCode?, ExpiresOn?, Condition, LotUnknown, Delta, RawCode?,
    IReadOnlyList<Guid> PhotoFileIds, CountedBy, DeviceId?, CountedAt, OperationKey`; `ReceiptCountKey Key`;
    `static ReceiptCount Record(Guid tenantId, Guid receiptId, ReceiptCountInput input, Guid countedBy, string operationKey)`;
    `CountedQuantity ToCounted()`.
  - `record CountedQuantity(Guid? CountId, Guid CountedBy, ReceiptCountKey Key, decimal Delta, IReadOnlyList<Guid> PhotoFileIds)` (the
    allocator's input, Task A2; a `LateCount` or a `LotMissing` builds one without a `CountId`).
  - `ReceiptTally`: `static IReadOnlyDictionary<ReceiptCountKey, decimal> Sum(IEnumerable<CountedQuantity> counts)`;
    `static void EnsureNotNegative(IEnumerable<CountedQuantity> existing, CountedQuantity next)` → `wms.receipt.count_negative`.
  - `WmsErrorCodes` (exact values): `InboundSourceNotReceivable = "wms.inbound.source_not_receivable"`,
    `InboundAlreadyReceived = "wms.inbound.already_received"`, `InboundLineWithoutVariant = "wms.inbound.line_without_variant"`,
    `InboundNotPhysical = "wms.inbound.not_physical"`, `InboundReceiptInProgress = "wms.inbound.receipt_in_progress"`,
    `InboundNothingReceived = "wms.inbound.nothing_received"`, `InboundShortfallNotAcknowledged = "wms.inbound.shortfall_not_acknowledged"`,
    `InboundNotFound = "wms.inbound.not_found"`, `InboundReceivingDisabled = "wms.inbound.receiving_disabled"`,
    `InboundWarehouseWithoutDock = "wms.inbound.warehouse_without_dock"`, `InboundPendingIncidents = "wms.inbound.pending_incidents"`,
    `ReceiptNotFound = "wms.receipt.not_found"`, `ReceiptEmpty = "wms.receipt.empty"`, `ReceiptCountNegative = "wms.receipt.count_negative"`,
    `ReceiptNotCounting = "wms.receipt.not_counting"`, `LotExpiryMismatch = "wms.lot.expiry_mismatch"`.

Rules the tests pin: `Open` skips snapshot lines with `ExpectedQty <= 0` (§12 I2), keeps the order as `Position`, rejects a source
type other than `PurchaseOrder` (`ArgumentException`); `RefreshVariants` only fills lines whose `VariantId` is null; `Close` and the
quantity methods on a `Closed` document throw `wms.document.invalid_transition`; `Record` rejects `Delta == 0`
(`ArgumentOutOfRangeException`, the validator gives the field), more than 5 photos or photos with `Good` (`wms.incident.evidence_invalid`,
§12 Q4), trims `LotCode`, keeps `CountedAt` as UTC without the ledger window (§12 I6).

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void OpeningCopiesTheLinesWithTheirPositionAndSkipsTheZeroOnes()
{   // snapshot: L1 qty 10, L2 qty 0, L3 qty 4 (variant null)
    Assert.Equal([L1, L3], doc.Lines.Select(l => l.SourceLineId));
    Assert.Equal([0, 1], doc.Lines.Select(l => l.Position));
    Assert.Null(doc.Lines[1].VariantId);
    Assert.Equal(InboundDocumentStatus.Open, doc.Status); Assert.Equal(1, doc.Version);
}
[Fact] public void RefreshingVariantsOnlyFillsTheLinesThatHadNone()          // L1 keeps its variant, L3 gets the new one
[Fact] public void RemainingIgnoresQuarantineAndShortfallCountsDamagedAsArrived()
{   // expected 10, received 6, quarantined 3, damaged 1
    Assert.Equal(4m, line.Remaining); Assert.Equal(3m, line.ShortfallQty);
}
[Fact] public void NothingArrivedLooksAtReceivedQuarantinedAndDamaged()
[Fact] public void AClosedDocumentRejectsQuantityChangesAndASecondClose()   // code wms.document.invalid_transition
[Fact] public void ConfirmingAndDiscardingBumpTheReceiptVersionAndCountingDoesNot()
[Fact] public void AConfirmedReceiptCannotBeDiscarded()                       // code wms.receipt.not_counting
[Fact] public void PhotosOnlyTravelWithADamagedCount()                        // Good + 1 photo → wms.incident.evidence_invalid; Damaged + 6 → same code
[Fact] public void TheTallySumsDeltasPerKeyAndTwoOperatorsAdd()               // A +3, B +2, A −1 on the same key → 4
[Fact] public void ACorrectionBelowZeroIsRejected()                           // existing +2, next −3 → wms.receipt.count_negative
[Fact] public void TheSameVariantWithAnotherLotIsAnotherKey()
```

- [ ] **Step 2: Run, expect RED (compile)**

Run: `dotnet build tests/Modules/Wms/Modules.Wms.UnitTests`
Expected: FAIL, `CS0246` on `InboundDocument`, `Receipt`, `ReceiptCount`.

- [ ] **Step 3: Implement the types listed in Interfaces** (no EF attributes; private parameterless constructors for EF, as `Incident`).

- [ ] **Step 4: Run, expect GREEN**

Run: `dotnet test tests/Modules/Wms/Modules.Wms.UnitTests --filter "FullyQualifiedName~Modules.Wms.UnitTests.Inbound"`
Expected: PASS (11 tests).

- [ ] **Step 5: Commit** — `feat(wms): add the inbound document, receipt and count model`

### Task A2: The allocator of spec §6.3

**Files:**
- Create: `src/Modules/Wms/Modules.Wms.Domain/Inbound/ReceiptAllocator.cs`
- Test: `tests/Modules/Wms/Modules.Wms.UnitTests/Inbound/ReceiptAllocatorTests.cs`

**Interfaces:**
- Consumes: `CountedQuantity`, `ReceiptCountKey`, `ReceiptCondition` (A1); `StockStatus` (`Inventory`).
- Produces:
  - `ReceiptAllocationKind { Received, OverReceipt, Unexpected, Damaged, LotMissing }`
  - `record InboundLineState(Guid SourceLineId, Guid? VariantId, decimal Remaining)`
  - `record ReceiptAllocation(ReceiptAllocationKind Kind, Guid VariantId, Guid? SourceLineId, string? LotCode, DateOnly? ExpiresOn, ReceiptCondition Condition, decimal Quantity, decimal? LineRemainingBefore, Guid? CountId, Guid CountedBy, IReadOnlyList<Guid> PhotoFileIds)`
  - `static IReadOnlyList<ReceiptAllocation> ReceiptAllocator.Allocate(IReadOnlyList<InboundLineState> lines, IReadOnlyList<CountedQuantity> counts)`
  - `static StockStatus? ReceiptAllocator.StatusOf(ReceiptAllocationKind kind)` → `Received`, `Quarantine`, `Quarantine`, `Damaged`, `null`.

This is the one algorithm the tests do not fully determine; implement exactly this:

```text
1. Keys = ReceiptTally.Sum(counts); drop keys whose sum is 0.
2. LotUnknown keys (any condition) → LotMissing, split per count (rule N below). No stock.            (§12 B3)
3. Damaged keys (LotUnknown = false) → Damaged, split per count (rule N). Line quantities: damaged.   (§12 I5)
4. Good keys whose SourceLineId names a line of `lines` with VariantId == key.VariantId:
     group by line; inside a line order keys by ExpiresOn ascending (null last), then LotCode ordinal (null first);
     remaining = line.Remaining (mutable, per line);
     received = min(sum, remaining) → Received (LineRemainingBefore = remaining); remaining -= received;
     rest = sum - received        → OverReceipt (LineRemainingBefore = remaining after the Received part).
5. Every other Good key (no line, a line without variant, a line of another variant) → Unexpected, LineRemainingBefore null.
Rule N (net per count): walk the key's counts with Delta > 0 in CountId order (UUID v7 = server order; a CountId-less
   input is a single count), giving each min(its Delta, net still unassigned); counts that get 0 produce nothing.
Output order: Received, OverReceipt, Unexpected, Damaged, LotMissing; inside a kind, by line Position then key order.
```

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void WhatIsMissingIsReceivedAndTheRestIsOverReceipt()
{   // line remaining 10, Good 12
    Assert.Equal((Received, 10m, 10m), Pick(result, Received));
    Assert.Equal((OverReceipt, 2m, 0m), Pick(result, OverReceipt));   // (kind, qty, LineRemainingBefore)
}
[Fact] public void QuarantinedQuantityIsNotSubtractedFromWhatIsMissing()   // line state comes in with Remaining = expected − received
[Fact] public void AVariantNotInTheOrderIsUnexpected()
[Fact] public void ALineWithoutVariantTakesNothingAndItsGoodsAreUnexpected()
[Fact] public void ACountForOneLineNeverFillsAnotherLineOfTheSameVariant()     // Review Focus 3: L1 rem 5 gets 8 → 5 Received + 3 Over; L2 rem 5 untouched
[Fact] public void TwoLotsOnOneLineFillByExpiryThenCode()                       // lot B exp 2027-01, lot A exp 2026-12, rem 6, 4+4 → A 4 Received, B 2 Received + 2 Over
[Fact] public void DamagedGoesToDamagedWhateverIsMissing()
[Fact] public void EachDamagedCountIsItsOwnAllocationWithItsPhotos()           // two Damaged counts 2 and 1 → two allocations, CountId and photos kept
[Fact] public void NegativeCorrectionsShrinkTheDamagedIncidentsToTheNet()     // Review Focus 4: +3, +2, −4 → one allocation of 1 (the first count)
[Fact] public void ALotUnknownCountIsLotMissingAndMovesNothing()
[Fact] public void AZeroSumKeyProducesNothing()
[Fact] public void TheSameInputGivesTheSameOutput()                            // shuffle counts; assert sequence equality
```

- [ ] **Step 2: RED (compile)** — `dotnet build tests/Modules/Wms/Modules.Wms.UnitTests`; expected `CS0103 ReceiptAllocator`.
- [ ] **Step 3: Implement `ReceiptAllocator.Allocate` and `StatusOf`** as above.
- [ ] **Step 4: GREEN** — `dotnet test tests/Modules/Wms/Modules.Wms.UnitTests --filter "FullyQualifiedName~ReceiptAllocatorTests"`; 12 pass.
- [ ] **Step 5: Commit** — `feat(wms): split a receipt into received, quarantine and damaged`

### Task A3: Receiving incidents in the catalog

**Files:**
- Modify: `src/Modules/Wms/Modules.Wms.Domain/Control/IncidentType.cs`, `IncidentResolution.cs`, `IncidentSubject.cs`,
  `IncidentCatalog.cs`, `Incident.cs`
- Test: `tests/Modules/Wms/Modules.Wms.UnitTests/Control/IncidentCatalogTests.cs`, `IncidentLifecycleTests.cs` (new cases)

**Interfaces:**
- Produces:
  - `IncidentType` gains, **at the end**: `OverReceipt, UnexpectedItem, DamagedOnReceipt, ShortReceipt, LotMissing, LateCount`.
  - `IncidentResolution` gains, at the end: `ReturnToSupplier, WriteOff, CompleteLot`.
  - `IncidentSubject` gains three trailing optional parameters (existing callers keep compiling):
    `Guid? InboundDocumentId = null, Guid? ReceiptId = null, Guid? InboundSourceLineId = null`; `Incident` copies them into
    `InboundDocumentId`, `ReceiptId`, `InboundSourceLineId` (the last one lets `AcceptIntoStock` add to the line, §10b.12).
  - `IncidentCatalog.ResolutionsOf`: `OverReceipt`, `UnexpectedItem` → `{AcceptIntoStock, ReturnToSupplier}`; `DamagedOnReceipt` →
    `{ReturnToSupplier, WriteOff, Accept}`; `ShortReceipt` → `{Accept}`; `LotMissing` → `{CompleteLot}`; `LateCount` → `{AcceptIntoStock}`.
  - `IncidentCatalog.CanBeRejected`: `true` also for `LotMissing` (§12 B3) and `LateCount` (§5.4); `false` for the other four.
  - `IncidentCatalog.RequestsVerification`: `false` for the six. `DeclarableStandalone` and `DeclarableOnShort` do not change.
  - `IncidentCatalog.IsReceiving(IncidentType type)` → `true` for the six new types (used by B1's gate and by `close`).
  - `Incident.EnsureNotSelfResolution` blocks `AcceptIntoStock` **and `CompleteLot`** by the reporter (§12 Q2); `Incident.Resolve`
    requires a note for `ReturnToSupplier` and `WriteOff` (`wms.incident.invalid`, «La nota es obligatoria para devolver o dar de baja.»).

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory, InlineData(OverReceipt), InlineData(UnexpectedItem)]
public void QuarantinedGoodsAreAcceptedOrReturned(IncidentType t) =>
    Assert.Equal([AcceptIntoStock, ReturnToSupplier], IncidentCatalog.ResolutionsOf(t).Order());
[Fact] public void DamagedGoodsAreReturnedWrittenOffOrAccepted()
[Fact] public void AShortReceiptIsOnlyAccepted()
[Fact] public void ALotMissingIsCompletedOrRejected()
[Fact] public void ALateCountIsAcceptedIntoStockOrRejected()
[Fact] public void OnlyTheSixReceivingTypesAreReceiving()
// existing EveryTypeHasAnEntry and OnlyASyncConflictCanBeRejected: update the second to the new truth table.
// IncidentLifecycleTests:
[Fact] public void TheCounterCannotCompleteTheLotOfTheirOwnLotMissing()          // wms.incident.self_resolution
[Fact] public void ASystemReportedIncidentCanBeAcceptedIntoStockByAnyone()      // ReportedBy = Guid.Empty
[Fact] public void ReturningOrWritingOffWithoutANoteIsRejected()                // wms.incident.invalid
[Fact] public void TheInboundIdsTravelFromTheSubjectToTheIncident()
```

- [ ] **Step 2: RED (compile)** — `dotnet build tests/Modules/Wms/Modules.Wms.UnitTests`; expected `CS0117 'IncidentType' does not contain 'OverReceipt'`.
- [ ] **Step 3: Implement.** Keep the `switch` style of `IncidentCatalog` (an unknown type still throws).
- [ ] **Step 4: GREEN** — `dotnet test tests/Modules/Wms/Modules.Wms.UnitTests --filter "FullyQualifiedName~Modules.Wms.UnitTests.Control.Incident"`.
- [ ] **Step 5: Commit** — `feat(wms): add the receiving incident types and resolutions`

### Task A4: Persistence, migration and the reversal block

**Files:**
- Create: `src/Modules/Wms/Modules.Wms.Infrastructure/Persistence/InboundModel.cs` (mapping, like `IncidentModel`),
  `InboundDocumentRepository.cs`, `ReceiptRepository.cs`, `WmsSettingsRepository.cs`; migration `AddInboundReceiving`
- Create: `src/Modules/Wms/Modules.Wms.Application/Inbound/IInboundDocumentRepository.cs`, `IReceiptRepository.cs`, `IWmsSettingsRepository.cs`
- Modify: `WmsDbContext.cs` (call `InboundModel.Configure`), `IncidentModel.cs` (three columns, widened CHECKs, one index),
  `WmsInfrastructureExtensions.cs` (registrations), `Modules.Wms.Domain/Inventory/InventoryDocumentTypes.cs`,
  `Modules.Wms.Application/Inventory/ReverseMovement.cs:77`
- Test: `tests/Modules/Wms/Modules.Wms.IntegrationTests/Inbound/InboundReceivingMigrationTests.cs`,
  `tests/Modules/Wms/Modules.Wms.IntegrationTests/ReverseMovementApiTests.cs` (new case)

**Interfaces:**
- Consumes: A1 and A3 types; `IWmsUnitOfWork`; `IncidentStatus`.
- Produces (Application, namespace `Modules.Wms.Application`):
  - `IWmsSettingsRepository.FindAsync(Guid tenantId, CancellationToken ct) : Task<WmsSettings?>` (no tracking).
  - `IInboundDocumentRepository`: `void Add(InboundDocument)`; `Task<InboundDocument?> GetAsync(Guid tenantId, Guid id, CancellationToken)`
    (tracked, with lines); `Task<InboundDocument?> FindOpenBySourceAsync(Guid tenantId, string sourceType, Guid sourceId, CancellationToken)`
    (tracked); `Task<bool> HasClosedForSourceAsync(Guid tenantId, string sourceType, Guid sourceId, CancellationToken)`;
    `Task<IReadOnlyDictionary<Guid, Guid>> FindOpenIdsBySourceAsync(Guid tenantId, IReadOnlyCollection<Guid> sourceIds, CancellationToken)`;
    `Task<IReadOnlySet<Guid>> FindClosedSourcesAsync(Guid tenantId, IReadOnlyCollection<Guid> sourceIds, CancellationToken)`;
    `Task<(IReadOnlyList<InboundDocument> Items, int Total)> ListAsync(Guid tenantId, InboundDocumentStatus? status, Guid? warehouseId, int page, int pageSize, CancellationToken)`
    (no tracking, `opened_at DESC, id DESC`); `Task<decimal> SumExpectedAsync(Guid tenantId, Guid? warehouseId, Guid? ownerId, Guid? variantId, CancellationToken)`
    (`SUM(GREATEST(0, expected_qty - received_qty))` over lines of `Open` documents, §10b.12).
  - `IReceiptRepository`: `void Add(Receipt)`; `void AddCount(ReceiptCount)`; `Task<bool> LockAsync(Guid tenantId, Guid receiptId, CancellationToken)`
    (`SELECT id … FOR UPDATE`, no EF composition on top — copy `WarehouseTaskRepository.LockAsync:21-27`; requires the transaction);
    `Task<Receipt?> GetAsync(Guid tenantId, Guid id, CancellationToken)` (tracked); `Task<Receipt?> FindCountingAsync(Guid tenantId, Guid inboundDocumentId, CancellationToken)`;
    `Task<IReadOnlyList<Receipt>> ListByDocumentAsync(Guid tenantId, Guid inboundDocumentId, CancellationToken)`;
    `Task<IReadOnlyList<ReceiptCount>> ListCountsAsync(Guid tenantId, Guid receiptId, CancellationToken)` (ordered by `id`);
    `Task<IReadOnlyDictionary<Guid, decimal>> SumCountingByLineAsync(Guid tenantId, Guid inboundDocumentId, CancellationToken)`
    (sum of deltas of the `Counting` receipt per `source_line_id`, `LotUnknown` included: «contado en curso», §7).
  - `InventoryDocumentTypes.InboundDocument = "InboundDocument"` — **not** added to `All` (§12 I3), so `CK_document_stock_states_type`
    and `reservations.demand_type` do not change.
  - `InventoryDocumentTypes.IsReversedFromDocument(string? type)` → `IsInventoryDocument(type) || type == InboundDocument`;
    `ReverseMovementHandler` uses it; for `InboundDocument` the message is «Este movimiento viene de una recepción: se deshace con las
    novedades de la recepción, no a mano.»; the code stays `wms.movement.reverse_from_document`.

Schema (column names are the contract the Purchases adapter reads in C1 — `wms.settings` above all):
- `wms.settings (tenant_id uuid PK, receiving_enabled boolean NOT NULL DEFAULT false, version bigint, updated_at timestamptz)`.
- `wms.inbound_documents` with the §5.2 columns; FK to `warehouses` and `owners` (RESTRICT); `CK_inbound_documents_status IN ('Open','Closed')`,
  `CK_inbound_documents_source_type IN ('PurchaseOrder')`; unique partial `IX_inbound_documents_open_source (tenant_id, source_type, source_id) WHERE status = 'Open'`;
  `IX_inbound_documents_tenant_status (tenant_id, status, warehouse_id)`.
- `wms.inbound_document_lines (id, inbound_document_id FK CASCADE, source_line_id, variant_id NULL, code, name, expected_qty, received_qty, quarantined_qty, damaged_qty numeric(18,6), position)`;
  unique `(inbound_document_id, source_line_id)`; `CK_inbound_document_lines_quantities` all `>= 0`.
- `wms.receipts (id, tenant_id, inbound_document_id FK, status, started_by, started_at, confirmed_by, confirmed_at, version)`;
  `CK_receipts_status`; unique partial `IX_receipts_counting (inbound_document_id) WHERE status = 'Counting'` (§5.3).
- `wms.receipt_counts` with the §5.3 columns plus `tenant_id` (needed by §12 B2's index) and `lot_unknown boolean` (§12 B3: tells a
  «No sé el lote» delta apart from a lot-less variant even if the profile changes later); `photo_file_ids jsonb` (as
  `document_stock_states.skipped_line_ids`); `CK_receipt_counts_condition IN ('Good','Damaged')`, `CK_receipt_counts_delta delta <> 0`;
  unique `IX_receipt_counts_operation_key (tenant_id, operation_key)` (§12 B2). Insert-only (no update path in the repository).
- `wms.incidents`: `inbound_document_id`, `receipt_id`, `inbound_source_line_id` (uuid NULL); `CK_incidents_type` and
  `CK_incidents_resolution` rewritten with the new names (§12 minor); index
  `IX_incidents_inbound_open (tenant_id, inbound_document_id, type) WHERE status IN ('Open','InReview') AND inbound_document_id IS NOT NULL`.
- Backfill in `Up`, after the tables (§12 I1; `receiving_dock_id` came nullable and unfilled in `20261128042741_AddWarehouseReceivingLocationIds.cs:14-19`):

```sql
UPDATE wms.warehouses w SET receiving_dock_id = d.id
FROM (SELECT DISTINCT ON (warehouse_id) warehouse_id, id FROM wms.locations
      WHERE role = 'Receiving' AND kind = 'Dock'
      ORDER BY warehouse_id, (code = 'REC-01') DESC, id) d
WHERE w.id = d.warehouse_id AND w.receiving_dock_id IS NULL;
```

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task TheMigrationBackfillsTheReceivingDockOfOldWarehouses()
{   // migrate to AddWarehouseReceivingLocationIds, create a warehouse, null its receiving_dock_id, migrate to latest
    Assert.Equal(dockLocationId, await ScalarAsync<Guid>(db, "SELECT receiving_dock_id FROM wms.warehouses WHERE id = @w", ("w", wh)));
}
[Fact] public async Task AWarehouseWithoutAReceivingDockStaysNull()
[Fact] public async Task OnlyOneOpenDocumentPerPurchaseOrderEvenInAnotherWarehouse()   // 23505 on IX_inbound_documents_open_source; a Closed one plus an Open one is fine
[Fact] public async Task OnlyOneCountingReceiptPerDocument()                           // 23505 on IX_receipts_counting
[Fact] public async Task ACountOperationKeyIsUniquePerTenant()                         // 23505 on IX_receipt_counts_operation_key; other tenant same key OK
[Fact] public async Task TheIncidentChecksAdmitTheReceivingTypesAndResolutions()       // insert OverReceipt + ReturnToSupplier passes; 'Bogus' fails 23514
[Fact] public async Task ASettingsRowRoundTripsThroughTheRepository()
[Fact] public async Task TheRepositoryRoundTripsADocumentWithLinesAReceiptAndItsCounts()
// ReverseMovementApiTests
[Fact] public async Task ReversingAMovementOfAnInboundDocumentIsRejected()             // post via IInventoryLedger with LedgerDocument("InboundDocument", …); 422 wms.movement.reverse_from_document
```

- [ ] **Step 2: RED (compile)** — `dotnet build tests/Modules/Wms/Modules.Wms.IntegrationTests`; expected `CS0246 IInboundDocumentRepository`.
- [ ] **Step 3: Implement** the mapping (enums as text, `version` bigint fixed by hand, quantities `numeric(18,6)`, as `IncidentModel`),
  the repositories, the registrations, then generate the migration with the command of Global Constraints and add the backfill SQL
  to its `Up` (keep `Down` dropping only what `Up` created; the backfill is not undone).
- [ ] **Step 4: GREEN** — each test by name, e.g.
  `dotnet test tests/Modules/Wms/Modules.Wms.IntegrationTests --filter "FullyQualifiedName~TheMigrationBackfillsTheReceivingDockOfOldWarehouses" -- xUnit.MaxParallelThreads=4`.
- [ ] **Step 5: Commit** — `feat(wms): persist inbound documents, receipts and counts`

### Task A5: Ports: the purchase order reader and the receiving gate

**Files:**
- Create: `src/Modules/Wms/Modules.Wms.Application/Inbound/IWmsPurchaseOrderReader.cs`, `ReceivingGate.cs`
- Create: `src/Bootstrapper/WmsPurchaseOrderReader.cs`
- Modify: `src/Modules/Purchases/Modules.Purchases.Application/Ports.cs` (`IPurchaseOrderRepository.SearchReceivableAsync`),
  `src/Modules/Purchases/Modules.Purchases.Infrastructure/Persistence/PurchaseOrderRepository.cs`,
  `src/Bootstrapper/QepServiceCollectionExtensions.cs` (register adapter and gate)
- Test: `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/WmsPurchaseOrderReaderAdapterTests.cs` (the project that knows how
  to build confirmed orders, precedent `CityCorrectionInsightsTests` in Shopify), `tests/Modules/Wms/Modules.Wms.IntegrationTests/Inbound/ReceivingGateTests.cs`

**Interfaces:**
- Consumes: `IPurchaseOrderRepository.GetAsync`, `IPurchasesSupplierLookup.FindManyAsync/SearchIdsAsync`
  (`Ports.cs:101-111`), `ListPurchaseOrdersHandler.SupplierSearchLimit = 200`, `ITenantModules`, `TenantModuleKeys.Wms`.
- Produces:
  - Purchases: `Task<(IReadOnlyList<PurchaseOrder> Items, int Total)> SearchReceivableAsync(Guid tenantId, string? numberSearch, IReadOnlyCollection<Guid>? supplierIdsMatchingSearch, int page, int pageSize, CancellationToken)`
    — only `Confirmed`, linked ones included, ordered by the `Confirmed` history entry's `occurred_at DESC`, then `id DESC` (§10b.11), lines loaded.
  - WMS: `enum WmsPurchaseOrderStatus { Draft, Sent, Confirmed, Received, Cancelled }` (mapped by name);
    `record WmsReceivableOrder(Guid Id, string Number, string SupplierName, DateTimeOffset ConfirmedAt, int LineCount)`;
    `record WmsPurchaseOrderLine(Guid LineId, Guid? VariantId, string Code, string Name, decimal Quantity)`;
    `record WmsPurchaseOrder(Guid Id, string Number, WmsPurchaseOrderStatus Status, string SupplierName, IReadOnlyList<WmsPurchaseOrderLine> Lines)`;
    `IWmsPurchaseOrderReader.ListReceivableAsync(Guid tenantId, string? search, int page, int pageSize, CancellationToken) : Task<(IReadOnlyList<WmsReceivableOrder> Items, int Total)>`;
    `IWmsPurchaseOrderReader.GetAsync(Guid tenantId, Guid id, CancellationToken) : Task<WmsPurchaseOrder?>`.
    `Quantity = ConfirmedQuantity ?? Quantity`; a line where that is `null` or `0` is **not** returned (§12 I2).
  - `ReceivingGate(IWmsSettingsRepository settings, ITenantModules modules)`: `Task<bool> IsEnabledAsync(Guid tenantId, CancellationToken)`
    = row `ReceivingEnabled` **and** `(await modules.FindAsync(tenantId))?.IsEnabled(TenantModuleKeys.Wms) == true` (§12 I9, not
    `TenantModuleGuard`); `Task EnsureEnabledAsync(Guid tenantId, CancellationToken)` → `wms.inbound.receiving_disabled` (§12 B1).
    Registered scoped.

- [ ] **Step 1: Write the failing tests**

```csharp
// Purchases.IntegrationTests (resolve IWmsPurchaseOrderReader from factory.Services in a scope)
[Fact] public async Task TheAdapterListsOnlyConfirmedOrdersNewestConfirmationFirst()   // draft, sent, two confirmed (B confirmed after A) → [B, A]
[Fact] public async Task TheAdapterSearchesByNumberOrSupplierName()
[Fact] public async Task TheAdapterReadsConfirmedQuantitiesAndDropsRejectedLines()     // confirm L2 with 0 → lines [L1]; L1 quantity = confirmed
[Fact] public async Task AnOrderOfAnotherTenantIsNull()
// Wms.IntegrationTests
[Fact] public async Task WithoutASettingsRowReceivingIsOff()
[Fact] public async Task TheRowOnButTheWmsModuleOffIsOff()
[Fact] public async Task TheRowOnAndTheModuleOnIsOn()
[Fact] public async Task EnsuringWhileOffIsReceivingDisabled()                          // WmsDomainException code wms.inbound.receiving_disabled
```

- [ ] **Step 2: RED (compile)** — `dotnet build tests/Modules/Purchases/Modules.Purchases.IntegrationTests` and the WMS one; expected `CS0246 IWmsPurchaseOrderReader`.
- [ ] **Step 3: Implement.** The adapter maps the search like `ListPurchaseOrdersHandler` (number OR supplier ids, `SupplierSearchLimit`),
  takes `SupplierName` from `IPurchasesSupplierLookup.FindManyAsync` (fallback `PurchaseOrderComposer.UnknownName`) and `ConfirmedAt`
  from the history entry with status `Confirmed`.
- [ ] **Step 4: GREEN** — by name, Purchases and WMS projects, one run at a time.
- [ ] **Step 5: Commit** — `feat(wms): read purchase orders and the receiving switch through ports`

**End of Block A:** run whole, once each and one at a time: `InboundReceivingMigrationTests`, `ReverseMovementApiTests`,
`ReceivingGateTests` (WMS) and `WmsPurchaseOrderReaderAdapterTests` (Purchases); `dotnet test tests/ArchitectureTests/ArchitectureTests`
(`WmsLayerTests` and `CompositionRootTests` green, unchanged). **Review A:** the allocator against §6.3/§12 B3/I5, the area rule, the
migration is expand-only and its backfill, and the column names of `wms.settings`.

---

## Block B — Receiving flows and HTTP

Shared test support for the whole block: `tests/Modules/Wms/Modules.Wms.IntegrationTests/Inbound/ReceivingTestSupport.cs` (created in
B1) with a `FakePurchaseOrderReader : IWmsPurchaseOrderReader` (in-memory orders per tenant, mutable status) registered through
`OpenAsync(configureServices: …)` replacing the real adapter, `EnableReceivingAsync(PostgreSqlContainer db, string tenantId)`
(`INSERT INTO wms.settings … receiving_enabled = true`), `ConfirmedOrder(params (Guid lineId, Guid? variantId, decimal qty)[] lines)`,
and HTTP helpers per route. Variants come from `WmsApiHarness.CreateVariantAsync`. A second member for separation of duties comes
from `WmsApiHarness.SeedCallerMembershipAsync`.

Every write route below calls `ReceivingGate.EnsureEnabledAsync` **after** `WmsAuthorization.EnsureAsync` (a 403 stays a 403) and
before anything else; every read route answers an empty page / 404 when the gate is off (§12 B1).

### Task B1: Open, receivable orders and the inbound document reads

**Files:**
- Create: `src/Modules/Wms/Modules.Wms.Application/Inbound/InboundDtos.cs`, `OpenInboundDocument.cs`, `ListReceivableOrders.cs`,
  `ListInboundDocuments.cs`, `GetInboundDocument.cs`, `InboundDocumentComposer.cs`
- Create: `src/Modules/Wms/Modules.Wms.Api/InboundEndpoints.cs`; Modify: `WmsEndpoints.cs` (map it), `WmsPorts.cs`
  (`WmsAuditActions.InboundOpened = "wms.inbound.opened"`, `ReceiptConfirmed = "wms.receipt.confirmed"`,
  `ReceiptDiscarded = "wms.receipt.discarded"`, `InboundClosed = "wms.inbound.closed"`; `Resources.InboundDocument = "wms.inbound_document"`,
  `Resources.Receipt = "wms.receipt"`), `WmsSupport.cs` (`WmsNotFound.InboundDocument`, `WmsNotFound.Receipt`),
  `QepServiceCollectionExtensions.cs` (handlers)
- Test: `tests/Modules/Wms/Modules.Wms.UnitTests/Inbound/InboundRoutesTests.cs` (copy of `IncidentRoutesTests`),
  `tests/Modules/Wms/Modules.Wms.IntegrationTests/Inbound/InboundDocumentApiTests.cs`, `ReceivingTestSupport.cs`

**Interfaces:**
- Consumes: A1–A5; `IDocumentStockStates.FindAsync`; `IWarehouseRepository.GetAsync` (`ReceivingDockId`, `IsActive`);
  `IOwnerRepository.GetSelfAsync`; `IWmsProvisioner.EnsureAsync`; `IVariantProfileRepository.GetOrCreateDefaultAsync` and `ListAsync`;
  `IIdentifierRepository.ListByTargetAsync`; `IdempotencyScope`, `IOperationReceipts`, `IWmsAuditRecorder`, `WmsPaging`.
- Produces:
  - Routes (all under `/api/v1/tenants/{tenantId:guid}/wms`): `GET /inbound/receivable-orders?search&page&pageSize` (`wms.receipt.perform`),
    `POST /inbound-documents` (`wms.receipt.perform`, `.RequireIdempotencyKey()`, 201 new / 200 existing),
    `GET /inbound-documents?status&warehouseId&page&pageSize` and `GET /inbound-documents/{id:guid}` (`wms.document.read`).
  - `record OpenInboundDocumentRequest(string? SourceType, Guid SourceId, Guid WarehouseId) : IIdempotentRequest`;
    `OpenInboundDocumentCommand(Guid TenantId, string SourceType, Guid SourceId, Guid WarehouseId) : ICommand<OpenedInboundDocument>`
    with `record OpenedInboundDocument(InboundDocumentDto Document, bool Created)`; validator: `SourceType == "PurchaseOrder"`.
  - DTOs (enums by name, every line even at zero):
    `ReceivableOrderDto(Guid Id, string Number, string SupplierName, DateTimeOffset ConfirmedAt, int LineCount, Guid? OpenDocumentId)`,
    `ReceivableOrderPageDto(IReadOnlyList<ReceivableOrderDto> Items, int Page, int PageSize, int TotalCount)`,
    `InboundLineDto(Guid SourceLineId, Guid? VariantId, string Code, string Name, int Position, decimal ExpectedQty, decimal ReceivedQty, decimal QuarantinedQty, decimal DamagedQty, decimal CountingQty, decimal ShortfallQty, IReadOnlyList<string> Barcodes, string? Tracking, bool TracksExpiry, string? BaseUom, int? BaseUomPrecision)`,
    `ReceiptSummaryDto(Guid Id, string Status, Guid StartedBy, DateTimeOffset StartedAt, Guid? ConfirmedBy, DateTimeOffset? ConfirmedAt, long Version)`,
    `InboundDocumentDto(Guid Id, string SourceType, Guid SourceId, string SourceNumber, string SupplierName, Guid WarehouseId, string Status, Guid OpenedBy, DateTimeOffset OpenedAt, Guid? ClosedBy, DateTimeOffset? ClosedAt, long Version, Guid? CountingReceiptId, IReadOnlyList<InboundLineDto> Lines, IReadOnlyList<ReceiptSummaryDto> Receipts)`,
    `InboundDocumentSummaryDto(Guid Id, string SourceNumber, string SupplierName, Guid WarehouseId, string Status, DateTimeOffset OpenedAt, int LineCount, long Version)`,
    `InboundDocumentPageDto(IReadOnlyList<InboundDocumentSummaryDto> Items, int Page, int PageSize, int TotalCount)`.
  - `InboundDocumentComposer.ComposeAsync(InboundDocument doc, CancellationToken) : Task<InboundDocumentDto>` and
    `ComposeLinesAsync(InboundDocument doc, CancellationToken) : Task<IReadOnlyList<InboundLineDto>>` — `CountingQty` from
    `IReceiptRepository.SumCountingByLineAsync` (§10b.12: counting never moves document quantities), barcodes = identifiers of kind
    `Variant` of the line's variant (§12 I11), tracking/precision from the stored profile (nulls when there is none). Reused by B2.

Open (§6.1, §5.2, §5.6.3, §12 I1, I2): gate → validate → `IWmsProvisioner.EnsureAsync` → transaction → blocking
`LockAsync($"inbound-source:PurchaseOrder:{sourceId:N}")` (two phones opening at once: the second waits and gets the open one) →
existing open document (any warehouse) → return it with `Created = false` → otherwise: warehouse active and `ReceivingDockId` not null
(`wms.inbound.warehouse_without_dock`) → order via the port, `Status == Confirmed` else `wms.inbound.source_not_receivable` (also for
`null`) → `HasClosedForSourceAsync` → `wms.inbound.source_not_receivable` → document-stock row of the order `Received` →
`wms.inbound.already_received` → `GetOrCreateDefaultAsync` for each line variant (so reads find a profile; `wms.profile.variant_unknown`
propagates) → `InboundDocument.Open(owner = Self)` → audit `wms.inbound.opened` → `Record` receipt → save. Receivable list: port page,
`OpenDocumentId` from `FindOpenIdsBySourceAsync`, rows with a `Closed` document removed from the page (agent decision 3).

- [ ] **Step 1: Write the failing tests**

```csharp
// InboundRoutesTests (unit)
[Fact] public void EveryInboundRouteAsksForItsPermission()   // the 9 routes of §7 with their policy (B2–B4 add theirs to this table)
// InboundDocumentApiTests (integration)
[Fact] public async Task OpeningCreatesTheDocumentWithItsLines()            // 201; lines expected = confirmed; audit wms.inbound.opened = 1
[Fact] public async Task OpeningTwiceReturnsTheSameDocument()               // second POST other IK → 200, same id
[Fact] public async Task OpeningFromAnotherWarehouseReturnsTheOpenOne()     // 200, warehouseId = the first warehouse
[Fact] public async Task TwoConcurrentOpensCreateOneDocument()              // Task.WhenAll; one 201 + one 200, one row
[Fact] public async Task ACancelledOrReceivedOrderIsNotReceivable()         // 422 wms.inbound.source_not_receivable
[Fact] public async Task AnOrderWithAClosedDocumentIsNotReceivable()
[Fact] public async Task AnOrderTheBasicInventoryAlreadyReceivedIsRejected()// seed document_stock_states 'Received' → 422 wms.inbound.already_received
[Fact] public async Task AWarehouseWithoutDockCannotOpen()                  // null receiving_dock_id by SQL → 422 wms.inbound.warehouse_without_dock
[Fact] public async Task WithReceivingOffWritesAre422AndReadsAreEmpty()     // POST → wms.inbound.receiving_disabled; GET list empty; GET /{id} 404 wms.inbound.not_found
[Fact] public async Task TheReceivableListShowsTheOpenDocument()
[Fact] public async Task TheDocumentShowsEveryLineEvenAtZeroWithItsVariantFacts() // barcodes, tracking "None", baseUom "UND", precision 0
[Fact] public async Task OpeningWithoutReceiptPermissionIs403()
```

- [ ] **Step 2: RED (compile)** — `dotnet build tests/Modules/Wms/Modules.Wms.UnitTests` and the integration project; expected `CS0246 OpenInboundDocumentCommand`.
- [ ] **Step 3: Implement** handlers, composer, endpoints and registrations as above.
- [ ] **Step 4: GREEN** — unit routes test; integration by name.
- [ ] **Step 5: Commit** — `feat(wms): open inbound documents from confirmed purchase orders`

### Task B2: Start a receipt, count, and read the receipt

**Files:**
- Create: `src/Modules/Wms/Modules.Wms.Application/Inbound/StartReceipt.cs`, `RecordReceiptCount.cs`, `GetReceipt.cs`,
  `ReceivingCountPayload.cs`, `ReceivingIncidents.cs`
- Modify: `InboundEndpoints.cs`, `InboundDtos.cs`, `QepServiceCollectionExtensions.cs`, `InboundRoutesTests.cs`
- Test: `tests/Modules/Wms/Modules.Wms.IntegrationTests/Inbound/ReceiptCountApiTests.cs`

**Interfaces:**
- Consumes: B1; `TaskIncidentRecorder.ResolveEvidenceAsync(Guid tenantId, IReadOnlyList<Guid>? photoFileIds, CancellationToken)`
  (validates `WmsEvidence` files, `TaskIncidentRecorder.cs:169`); `IIncidentRepository.NextNumberAsync`, `WmsNumberingDay.OfAsync`;
  `IWmsCatalogReader.GetVariantsAsync` (`Kind`); `ILotRepository.FindAsync`; `WmsCaller.RequireAsync`.
- Produces:
  - Routes: `POST /inbound-documents/{id:guid}/receipts` (`wms.receipt.perform`, IK; 201 new / 200 the `Counting` one),
    `POST /receipts/{id:guid}/counts` (`wms.receipt.perform`, IK, always 200), `GET /receipts/{id:guid}` (`wms.document.read`).
  - `record RecordReceiptCountRequest(Guid VariantId, Guid? SourceLineId, decimal Delta, string? LotCode, DateOnly? ExpiresOn, string? Condition, IReadOnlyList<Guid>? PhotoFileIds, string? RawCode, string? DeviceId, DateTimeOffset CountedAt, bool UnreadableLabel, bool LotUnknown) : IIdempotentRequest`;
    validator: `Delta != 0`, `Condition` ∈ `Good|Damaged`, `RawCode` ≤ `Incident.RawCodeMaxLength`, `DeviceId` ≤ `WarehouseTask.DeviceIdMaxLength`,
    `LotUnknown` excludes `LotCode`/`ExpiresOn`.
  - `record ReceiptCountResultDto(Guid? CountId, Guid? LateCountIncidentId, Guid? UnreadableLabelIncidentId, decimal KeyTotal)`.
  - `ReceiptDto(Guid Id, Guid InboundDocumentId, string Status, long Version, Guid StartedBy, DateTimeOffset StartedAt, Guid? ConfirmedBy, DateTimeOffset? ConfirmedAt, IReadOnlyList<InboundLineDto> Lines, IReadOnlyList<ReceiptKeyDto> Keys)`,
    `ReceiptKeyDto(Guid VariantId, Guid? SourceLineId, string? LotCode, DateOnly? ExpiresOn, string Condition, bool LotUnknown, decimal Total, decimal Mine)`
    (`Mine` = the caller's deltas, §12 I11).
  - `record ReceivingCountPayload(Guid VariantId, Guid? SourceLineId, decimal Delta, string? LotCode, DateOnly? ExpiresOn, string Condition, bool LotUnknown, IReadOnlyList<Guid> PhotoFileIds, DateTimeOffset CountedAt, Guid CountedBy)`
    — serialized camelCase into `Incident.RawPayload` of a `LateCount` and a `LotMissing` (precedent: the rejected action of a
    `SyncConflict`); `ToCounted()` gives the allocator input.
  - `ReceivingIncidents` (scoped): `Task<Incident> ReportAsync(InboundDocument doc, Guid? receiptId, IncidentType type, IncidentSubject subject, string? note, string? rawPayload, IReadOnlyList<IncidentEvidence> evidence, Guid reportedBy, string? deviceId, string? operationKey, DateTimeOffset now, CancellationToken)`
    — numbers (`NOV-…`), fills `InboundDocumentId`/`ReceiptId`, location = the warehouse's dock, owner = the document's, adds to the repository. Used by B2–B5.

Start (§6.2, §12 I2): gate → transaction → blocking `LockAsync(doc.Id.ToString("D"))` (the same key that `TryLockDocumentAsync`
tries, `WmsUnitOfWork.cs:29-52`: confirm/close/discard of the same document get `wms.document.busy`, phones wait instead) → document
`Open` (`wms.document.invalid_transition` if not) → order via the port `Confirmed` (§10b.15) → return the `Counting` receipt if any →
else `RefreshVariants` from the order lines (+ `GetOrCreateDefaultAsync` for each newly filled variant) → `Receipt.Start`.

Count (§6.2, §12 B2, B3, I6, Q4, minor): validator → gate → transaction → `IReceiptRepository.LockAsync` (**blocking `FOR UPDATE`**, never
`TryLockDocumentAsync`) → receipt and document → **late** when the receipt is not `Counting`, the document is `Closed`, or the order is
no longer `Confirmed` (§12 I6, Q3): `LateCount` with `ReportedBy = member`, `OperationKey = IK`, payload, evidence, `ActualQty = |Delta|`
(`ExpectedQty` null) → 200 with `LateCountIncidentId`. **Otherwise** validate, in this order: catalog snapshot exists
(`wms.profile.variant_unknown`), `Kind == Physical` (`wms.inbound.not_physical`), profile `Tracking == Serial` (`wms.serial.required`),
`Tracking == Lot` needs `LotCode` unless `LotUnknown` (`wms.lot.required`), `TracksExpiry` needs `ExpiresOn` unless `LotUnknown`
(`wms.lot.expiry_required`), `Tracking == None` with a lot (`wms.lot.not_allowed`), existing lot with another expiry
(`wms.lot.expiry_mismatch`), delta precision (`wms.uom.precision_exceeded`), photos (`ResolveEvidenceAsync`, only with `Damaged`),
`SourceLineId` of a line without variant (`wms.inbound.line_without_variant`), `SourceLineId` of a line of another variant
(`ValidationException` on field `sourceLineId`, agent decision 1), `SourceLineId == null` for a variant that is in the order → the
first such line by `Position` (agent decision 1); then `ReceiptTally.EnsureNotNegative` **under the lock** → `AddCount` → if
`UnreadableLabel`, an `UnreadableLabel` incident (informative, `Accept`). `Record` receipt → save.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task StartingTwiceReturnsTheCountingReceipt()
[Fact] public async Task StartingRefreshesALinkedLineThatGainedItsVariant()      // fake order: L2 variant null at open, set before start → doc line L2 has it
[Fact] public async Task TwoPhonesCountingTheSameLineAdd()                        // A +3, B +2 → GET Keys total 5; A's Mine 3
[Fact] public async Task ARepeatedIdempotencyKeyCountsOnce()                     // same IK twice → same CountId, one row, KeyTotal unchanged
[Fact] public async Task ACountOnAConfirmedReceiptIsALateCount()                  // receipt set Confirmed by SQL; 200, LateCountIncidentId, reported_by = counter, operation_key = IK
[Fact] public async Task ACountWhenTheOrderWasCancelledIsALateCount()
[Fact] public async Task ACorrectionBelowZeroIs422()                               // wms.receipt.count_negative
[Fact] public async Task ALotTrackedVariantNeedsItsLotUnlessTheOperatorDoesNotKnowIt()   // wms.lot.required; lotUnknown true → 200, row lot_unknown = true
[Fact] public async Task ASerialVariantCannotBeReceived()                          // wms.serial.required
[Fact] public async Task AServiceIsNotPhysical()                                   // wms.inbound.not_physical
[Fact] public async Task AnExistingLotWithAnotherExpiryIs422()                     // wms.lot.expiry_mismatch
[Fact] public async Task PhotosOnlyWithDamagedAndOnlyEvidenceFiles()               // wms.incident.evidence_invalid
[Fact] public async Task ALineWithoutVariantCannotBeCounted()                      // wms.inbound.line_without_variant
[Fact] public async Task AnUnreadableLabelCountAlsoReportsTheIncident()
[Fact] public async Task CountingDoesNotBumpTheReceiptVersion()
[Fact] public async Task WithReceivingOffCountingIs422()                           // wms.inbound.receiving_disabled
```

- [ ] **Step 2: RED (compile)** — build; expected `CS0246 RecordReceiptCountCommand`.
- [ ] **Step 3: Implement** handlers, payload, `ReceivingIncidents`, routes (add them to `InboundRoutesTests`).
- [ ] **Step 4: GREEN** — by name.
- [ ] **Step 5: Commit** — `feat(wms): count receipts by deltas from several phones`

### Task B3: Confirm and discard

**Files:**
- Create: `src/Modules/Wms/Modules.Wms.Application/Inbound/ConfirmReceipt.cs`, `DiscardReceipt.cs`, `ReceivingStockPoster.cs`
- Modify: `src/Modules/Wms/Modules.Wms.Domain/Inventory/DocumentStockState.cs` (`MarkReceivedByWms`), `InboundEndpoints.cs`,
  `InboundDtos.cs`, `QepServiceCollectionExtensions.cs`, `InboundRoutesTests.cs`
- Test: `tests/Modules/Wms/Modules.Wms.IntegrationTests/Inbound/ReceiptConfirmApiTests.cs`,
  `tests/Modules/Wms/Modules.Wms.UnitTests/Inventory/DocumentStockStateTests.cs`

**Interfaces:**
- Consumes: A1–A5, B1–B2; `IInventoryLedger.PostAsync`; `IWarehouseRepository.GetVirtualLocationAsync(…, LocationRole.Supplier, …)`;
  `ILotRepository`, `Lot.Create`; `IDocumentStockStates`; `IWmsConfirmMetrics.RecordConfirmDuration`.
- Produces:
  - Routes: `POST /receipts/{id:guid}/confirm` (`wms.receipt.perform`, `.UseServerIdempotencyKey("receipt", "confirm")`),
    `POST /receipts/{id:guid}/discard` (`wms.receipt.perform`); bodies `record ReceiptVersionRequest(long Version) : IVersionedRequest`.
  - `record ReceiptConfirmationDto(Guid ReceiptId, long Version, Guid BatchId, IReadOnlyList<Guid> IncidentIds)`; discard returns `ReceiptDto`.
  - `void DocumentStockState.MarkReceivedByWms(DateTimeOffset now)` — `Status = ReceivedByWms`, `LastVersion` unchanged; throws
    `InvalidOperationException` when `Status == Received` (the handler checked first).
  - `ReceivingStockPoster` (scoped), the one path that puts receiving stock in the ledger (confirm, `CompleteLot`, `LateCount`):
    `Task<ReceivingPosting> PostAsync(InboundDocument doc, Guid receiptId, IReadOnlyList<CountedQuantity> counts, LedgerActor actor, string idempotencyKey, Guid actingMember, DateTimeOffset now, CancellationToken)`
    → `record ReceivingPosting(Guid? BatchId, IReadOnlyList<Incident> Incidents)`. It: takes
    `LockAsync($"inventory-document:{InventoryDocumentTypes.PurchaseOrder}:{doc.SourceId:N}")`; rereads the state row (`Received` →
    `wms.inbound.already_received`); `Allocate` with the current `Remaining` of each line (doc `Closed` → every line state with
    `Remaining = 0`, so Good becomes `OverReceipt`, §10b.14); creates missing lots (`Lot.Create`, owner `Self`, `FlushAsync` before the
    ledger as `ProposeAdjustment.cs:232-237`); builds **one** batch `SUPPLIER(status) → dock(status)` (same status at both ends,
    reason `Receipt`, `LedgerDocument("InboundDocument", receiptId, sourceLineId)`, `occurredAt = now`, §12 I6 and minor); applies the
    allocations to the document; reports the incidents with `ReceivingIncidents` (`OverReceipt`/`UnexpectedItem`/`DamagedOnReceipt`
    with `ReportedBy = Guid.Empty`, evidence = the count's photos, `ExpectedQty = LineRemainingBefore`, `ActualQty = Quantity`; `LotMissing`
    with `ReportedBy = CountedBy` and the payload); creates or marks the state row `ReceivedByWms`; `doc.Touch()`. With no stock
    allocation (all `LotMissing`) it skips the ledger and returns `BatchId = null`.

Confirm (§6.3, §5.6.3, §12 B2, I1, I6, I7, Q2): gate → transaction → `TryLockDocumentAsync(doc)` (`wms.document.busy`) → receipt row
`LockAsync` → `WmsVersions.Ensure(receipt.Version, version)` → receipt `Counting` (`wms.receipt.not_counting`) → order `Confirmed`
(`wms.inbound.source_not_receivable`, §10b.15) → dock not null (`wms.inbound.warehouse_without_dock`) → counts (`wms.receipt.empty` if
none) → `ReceivingStockPoster.PostAsync(actor = member, key = SK)` → `receipt.Confirm` → audit `wms.receipt.confirmed` → `Record` →
save; measure with `IWmsConfirmMetrics`. Discard (§6.7): gate → transaction → `TryLockDocumentAsync` → receipt lock → version →
`Discard` → audit `wms.receipt.discarded` → save; counts stay, nothing else.

- [ ] **Step 1: Write the failing tests**

```csharp
// unit
[Fact] public void MarkingReceivedByWmsKeepsTheVersion()
[Fact] public void AnOrderTheBasicInventoryReceivedCannotBeMarked()
// integration
[Fact] public async Task ConfirmingPutsTheExpectedInReceivedAndTheRestInQuarantine()  // L1 exp 10, count 12 Good → (REC,Received) 10, (REC,Quarantine) 2, SUPPLIER −12; line received 10, quarantined 2; one OverReceipt reported_by 00000000…
[Fact] public async Task AnUnexpectedVariantGoesToQuarantineWithItsIncident()
[Fact] public async Task DamagedGoesToDamagedWithOneIncidentPerCountAndItsPhotos()      // two damaged counts → two DamagedOnReceipt, hasEvidence true on the one with photos
[Fact] public async Task ALotTrackedCountCreatesTheLotAndPostsWithIt()
[Fact] public async Task ALotUnknownCountBecomesLotMissingAtConfirmAndMovesNothing()
[Fact] public async Task ConfirmingMarksTheOrderReceivedByWms()                        // document_stock_states row status ReceivedByWms
[Fact] public async Task ConfirmingTwiceWithTheSameVersionReturnsTheSameBatch()         // SK replay → 200 same BatchId, one batch in stock_movements
[Fact] public async Task ConfirmingWithAStaleVersionIs412()
[Fact] public async Task ConfirmingWithTheOrderCancelledIs422()                         // wms.inbound.source_not_receivable; receipt still Counting
[Fact] public async Task ConfirmingAfterTheBasicInventoryReceivedIs422()                // seed state Received after open → wms.inbound.already_received
[Fact] public async Task AnEmptyReceiptIs422()                                          // wms.receipt.empty
[Fact] public async Task AConfirmOnABlockedDockChangesNothingAndCanBeRetried()          // Review Focus 5: dock Blocked → 422 wms.location.blocked; no incident, no balance; unblock → confirm 200
[Fact] public async Task ASecondReceiptOnlyFillsWhatIsStillMissing()                    // receipt 1: 6 of 10; receipt 2: 6 → 4 Received + 2 Over
[Fact] public async Task DiscardingKeepsTheCountsAndMovesNothing()
[Fact] public async Task TheMovementsCannotBeReversedByHand()                           // reverse one → 422 wms.movement.reverse_from_document
[Fact] public async Task AReplayedCountAfterConfirmReturnsTheOriginalResponse()         // Review Focus 2: same IK after confirm → 200 same CountId, no LateCount row
[Fact] public async Task ACountRacingAConfirmEndsInTheReceiptOrInALateCountExactlyOnce() // Review Focus 1: 20 counts of 1 ∥ confirm; confirmed quantity + LateCount actual_qty = 20, no IK in both
```

- [ ] **Step 2: RED (compile)** — build; expected `CS0246 ConfirmReceiptCommand`.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: GREEN** — by name.
- [ ] **Step 5: Commit** — `feat(wms): confirm receipts into the ledger with their incidents`

### Task B4: Close the inbound document and publish `wms.inbound.closed.v1`

**Files:**
- Create: `src/Modules/Wms/Modules.Wms.Application/Inbound/CloseInboundDocument.cs`, `ShortfallNotAcknowledgedException.cs`
- Modify: `src/Modules/Wms/Modules.Wms.Application/Inventory/IWmsEventPublisher.cs`, `Modules.Wms.Infrastructure/Persistence/WmsEventPublisher.cs`,
  `IIncidentRepository.cs` + `IncidentRepository.cs` (`CountOpenByInboundAsync`), `InboundEndpoints.cs`, `QepServiceCollectionExtensions.cs`, `InboundRoutesTests.cs`
- Test: `tests/Modules/Wms/Modules.Wms.IntegrationTests/Inbound/InboundCloseApiTests.cs`

**Interfaces:**
- Produces:
  - Route `POST /inbound-documents/{id:guid}/close` (`wms.discrepancy.resolve`, `.UseServerIdempotencyKey("inbound", "close")`);
    `record CloseInboundDocumentRequest(long Version, bool AcceptShortfall) : IVersionedRequest`; returns `InboundDocumentDto`.
  - `Task<int> IIncidentRepository.CountOpenByInboundAsync(Guid tenantId, Guid inboundDocumentId, IReadOnlyCollection<IncidentType> types, CancellationToken)`.
  - `ShortfallNotAcknowledgedException(IReadOnlyList<InboundShortfall> lines) : WmsDomainException, IHasProblemExtensions` — code
    `wms.inbound.shortfall_not_acknowledged`, extension `lines = [{ sourceLineId, code, expectedQty, arrivedQty, shortfallQty }]`.
  - Event contract (camelCase positional records, public in Application so the payload is pinned by a test):
    `record InboundClosedEvent(Guid tenantId, Guid inboundDocumentId, Guid purchaseOrderId, Guid warehouseId, DateTimeOffset closedAt, Guid closedBy, bool closedWithShortfall, IReadOnlyList<InboundClosedLine> lines)`
    with `const string EventName = "wms.inbound.closed.v1"`; `record InboundClosedLine(Guid sourceLineId, decimal expectedQty, decimal receivedQty, decimal damagedQty)`
    (§5.5 plus `damagedQty`, §12 Q1); `void IWmsEventPublisher.PublishInboundClosed(InboundClosedEvent evt, DateTimeOffset occurredAt)`
    with `CorrelationId = purchaseOrderId`.

Close (§6.7, §12 B3, Q1, Q3): gate → transaction → `TryLockDocumentAsync` → version → `EnsureOpen` → no `Counting` receipt
(`wms.inbound.receipt_in_progress`) → no open `LotMissing`/`LateCount` of the document (`wms.inbound.pending_incidents`) → order via the
port: **if `Cancelled`**, close with no checks below, no `ShortReceipt`, `closedWithShortfall = false` (§12 Q3); **otherwise**
`NothingArrived` → `wms.inbound.nothing_received`; shortfalls and `!AcceptShortfall` → the exception above; one `ShortReceipt` per
short line (`ReportedBy = Guid.Empty`, `ExpectedQty = expected`, `ActualQty = arrived`, note «Faltaron {n}», then
`ResolveBySystem(Accept, …)`) → `doc.Close(member)` → publish → audit `wms.inbound.closed` → `Record` → save.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task ClosingACompleteDocumentPublishesTheEventWithoutShortfall()   // outbox row wms.inbound.closed.v1; payload closedBy = member, closedWithShortfall false, lines with damagedQty
[Fact] public async Task ClosingShortWithoutAcceptingIs422WithTheLines()                // problem.lines[0].shortfallQty = 3
[Fact] public async Task ClosingShortAcceptingCreatesOneResolvedShortReceiptPerLine()  // status Resolved, resolution Accept, actual_qty = received + damaged
[Fact] public async Task DamagedCountsAsArrived()                                       // exp 10, received 8, damaged 2 → no shortfall
[Fact] public async Task ClosingWithAReceiptInProgressIs422()                           // wms.inbound.receipt_in_progress
[Fact] public async Task ClosingWithNothingReceivedIs422()                              // wms.inbound.nothing_received
[Fact] public async Task ClosingWithAnOpenLotMissingOrLateCountIs422()                  // wms.inbound.pending_incidents
[Fact] public async Task OpenQuarantineIncidentsDoNotBlockClosing()                    // an open OverReceipt → 200
[Fact] public async Task ACancelledOrderClosesWithoutShortReceipts()                    // closedWithShortfall false, no ShortReceipt rows
[Fact] public async Task ClosingTwiceWithTheSameVersionReturnsTheSameResponse()         // SK; one outbox row
[Fact] public async Task ACountAfterClosingIsALateCountThatCanOnlyBeRejected()          // allowedResolutions [] and canBeRejected true
[Fact] public async Task ClosingNeedsDiscrepancyResolve()                               // only wms.receipt.perform → 403
```

- [ ] **Step 2: RED (compile)**. - [ ] **Step 3: Implement.** - [ ] **Step 4: GREEN** by name.
- [ ] **Step 5: Commit** — `feat(wms): close inbound documents and publish wms.inbound.closed.v1`

### Task B5: Resolving receiving incidents

**Files:**
- Create: `src/Modules/Wms/Modules.Wms.Application/Inbound/ReceivingIncidentResolver.cs`
- Modify: `src/Modules/Wms/Modules.Wms.Application/Incidents/ResolveIncident.cs` (command/validator/branch), `IncidentDtos.cs`
  (`ResolveIncidentRequest` + `string? LotCode, DateOnly? ExpiresOn` at the end; `IncidentDto` + `Guid? InboundDocumentId, Guid? ReceiptId, bool HasEvidence` at the end),
  `IncidentDtoComposer.cs` (`IncidentResolutionRules.Allowed` for receiving types), `QepServiceCollectionExtensions.cs`
- Test: `tests/Modules/Wms/Modules.Wms.IntegrationTests/Inbound/ReceivingIncidentResolutionApiTests.cs`,
  `tests/Modules/Wms/Modules.Wms.UnitTests/Control/IncidentRoutesTests.cs` (unchanged routes; re-run)

**Interfaces:**
- Consumes: `ReceivingStockPoster` (B3), `ReceivingCountPayload` (B2), `IncidentCatalog.IsReceiving` (A3).
- Produces: `ResolveIncidentCommand(Guid TenantId, Guid IncidentId, long Version, string Resolution, string? Note, string? LotCode, DateOnly? ExpiresOn)`;
  `ReceivingIncidentResolver.ResolveAsync(Incident incident, IncidentResolution resolution, Guid member, string? note, string? lotCode, DateOnly? expiresOn, string key, DateTimeOffset now, CancellationToken) : Task<IncidentResolutionDto>`
  (`CreatedTaskIds` stays `[]`); `IncidentResolutionRules.Allowed` keeps T2's `CanAcceptIntoStock` for `SyncConflict` and, for a
  receiving incident, offers the catalog resolutions except `AcceptIntoStock`/`CompleteLot` when its document is `Closed` (§6.5).

`ResolveIncidentHandler` keeps its order up to `EnsureCanResolve` (T2 lock: `TryLockDocumentAsync(incident)`); then, when
`incident.InboundDocumentId is not null`: `ReceivingGate.EnsureEnabledAsync` (§12 B1) and delegate to the resolver. The resolver takes
the blocking document lock `LockAsync(docId.ToString("D"))` (§10b.14) and does (§5.4, §10b.12–14):

| Type | Resolution | Ledger (one batch, `LedgerDocument("InboundDocument", incident.ReceiptId, incident.InboundSourceLineId)`) | Document |
| --- | --- | --- | --- |
| `OverReceipt`, `UnexpectedItem` | `AcceptIntoStock` | `(dock, Quarantine) → (dock, Received)`, `StatusChange` | `MoveQuarantinedToReceived` if it has a line |
| same | `ReturnToSupplier` (note) | `(dock, Quarantine) → (SUPPLIER, Quarantine)`, `ReturnToSupplier` | `RemoveQuarantined` if it has a line |
| `DamagedOnReceipt` | `ReturnToSupplier` (note) / `WriteOff` (note) / `Accept` | `→ SUPPLIER` / `→ ADJUSTMENT`, reason `ReturnToSupplier` / `WriteOff` / none | `RemoveDamaged` / `RemoveDamaged` / — |
| `LotMissing` | `CompleteLot` (`lotCode` required, `expiresOn` if the profile tracks expiry; order `Confirmed`, else `wms.inbound.source_not_receivable`, §12 Q3) | `ReceivingStockPoster.PostAsync` with the payload's count and that lot (children reported by the system) | by the poster |
| `LateCount` | `AcceptIntoStock` (doc `Open` and order `Confirmed`, else `wms.incident.resolution_not_allowed` / `wms.inbound.source_not_receivable`) | `ReceivingStockPoster.PostAsync` with the payload's count | by the poster |

Self-resolution (§12 Q2) is `Incident.EnsureNotSelfResolution` (A3); `ReturnToSupplier`/`WriteOff` need a note and are audited,
without a second-person rule. Audit stays `wms.incident.resolved` with the batch.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task AcceptingAnOverReceiptMovesItToReceivedAndAddsToTheLine()   // quarantined 2→0, received 10→12; balance (REC,Received) +2
[Fact] public async Task ReturningAnOverReceiptSendsItBackToTheSupplier()
[Fact] public async Task ReturningWithoutANoteIs422()                                    // wms.incident.invalid
[Fact] public async Task WritingOffDamagedSendsItToAdjustment()                          // reason WriteOff; damaged_qty decreases
[Fact] public async Task AcceptingDamagedLeavesItAtTheDock()
[Fact] public async Task CompletingTheLotPostsWithThatLot()                              // LotMissing 3, lot L-9 → (REC,Received) 3 lot L-9
[Fact] public async Task CompletingTheLotOverWhatIsMissingCreatesAnOverReceipt()
[Fact] public async Task TheCounterCannotCompleteTheirOwnLotMissing()                    // 422 wms.incident.self_resolution; another member → 200
[Fact] public async Task TheConfirmerCanAcceptTheOverReceiptOfTheirConfirmation()        // system-reported → 200 for the same member
[Fact] public async Task AcceptingALateCountAppliesItAsAConfirmationOfThatCount()
[Fact] public async Task ALateCountOnAClosedDocumentIsOnlyRejected()                     // AcceptIntoStock → 422 wms.incident.resolution_not_allowed; reject → 200
[Fact] public async Task ALotMissingCanBeRejected()
[Fact] public async Task WithReceivingOffResolvingAReceivingIncidentIs422()             // wms.inbound.receiving_disabled
[Fact] public async Task TheIncidentShowsItsInboundIdsAndHasEvidence()
[Fact] public async Task ResolvingASyncConflictStillWorksAsInT2()                        // regression: existing AcceptIntoStock path
```

- [ ] **Step 2: RED (compile)**. - [ ] **Step 3: Implement.** - [ ] **Step 4: GREEN** by name.
- [ ] **Step 5: Commit** — `feat(wms): resolve receiving incidents`

### Task B6: `expected` in the stock summary and tenant isolation

**Files:**
- Modify: `src/Modules/Wms/Modules.Wms.Application/Inventory/GetStockSummary.cs:24` and the comments of `GetStockSummaryHandler` and
  `StockSummaryDto` (`InventoryDtos.cs:49-59`)
- Test: `tests/Modules/Wms/Modules.Wms.IntegrationTests/StockQueryTests.cs` (new cases),
  `tests/Modules/Wms/Modules.Wms.IntegrationTests/Inbound/InboundTenantIsolationApiTests.cs`

**Interfaces:** Consumes `IInboundDocumentRepository.SumExpectedAsync` (A4). `StockTotalsDto` and `StockRowDto` do not change (§7).

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task ExpectedIsWhatOpenDocumentsStillMiss()          // exp 10, confirmed 6 → expected 4; quarantine and damage do not lower it
[Fact] public async Task ExpectedFollowsTheWarehouseAndVariantFilters()
[Fact] public async Task AClosedDocumentExpectsNothing()
[Fact] public async Task CountingDoesNotLowerExpected()
// InboundTenantIsolationApiTests
[Theory, MemberData(nameof(EveryInboundRoute))]                        // the 9 routes of §7 + resolve of a receiving incident
public async Task AnotherTenantGets403(string method, string route)     // caller of OtherTenantId on TenantId's resources → 403, never 404
```

- [ ] **Step 2: RED** — the build passes; `ExpectedIsWhatOpenDocumentsStillMiss` fails (`Assert.Equal 4 / actual 0`), run by name.
- [ ] **Step 3: Implement** `Expected: await documents.SumExpectedAsync(...)`.
- [ ] **Step 4: GREEN** by name. - [ ] **Step 5: Commit** — `feat(wms): show what open inbound documents still expect`

**End of Block B:** run whole, once each and one at a time: `InboundDocumentApiTests`, `ReceiptCountApiTests`, `ReceiptConfirmApiTests`,
`InboundCloseApiTests`, `ReceivingIncidentResolutionApiTests`, `InboundTenantIsolationApiTests`, `StockQueryTests`,
`ReverseMovementApiTests`, `Incidents/IncidentApiTests`, `Incidents/AcceptIntoStockRulesApiTests`; WMS unit tests whole;
`ArchitectureTests` whole. **Review B:** lock order on every path, `Record` before `SaveChanges`, one ledger call per transaction, the
gate on every write, BFF shapes.

---

## Block C — Purchases

### Task C1: The switch blocks the manual receive

**Files:**
- Modify: `src/Modules/Purchases/Modules.Purchases.Application/Ports.cs` (`IReceivingModeReader`),
  `Modules.Purchases.Domain/PurchasesErrorCodes.cs` (`ReceiveByWms = "purchases.order.receive_by_wms"`),
  `Modules.Purchases.Application/TransitionPurchaseOrder.cs`, `PurchaseOrderComposer.cs` (`AllowedActions`, `PurchaseOrderComposer.cs:114-127`),
  `src/Bootstrapper/QepServiceCollectionExtensions.cs`, `.claude/rules/sql-entre-modulos.md` (one entry for the adapter)
- Create: `src/Bootstrapper/PurchasesReceivingModeReader.cs`
- Test: `tests/Modules/Purchases/Modules.Purchases.UnitTests/PurchaseOrderComposerTests.cs` (+ fake in `PurchasesFakes.cs`),
  `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/PurchaseOrderTransitionApiTests.cs` (new cases),
  `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/ReceivingModeReaderTests.cs`

**Interfaces:**
- Produces: `interface IReceivingModeReader { Task<bool> IsReceivingEnabledAsync(Guid tenantId, CancellationToken ct); }` (§5.6.1).
  The adapter runs `SELECT receiving_enabled FROM wms.settings WHERE tenant_id = @t` on the `PurchasesDbContext` connection (no row
  → false) and returns false unless `ITenantModules.FindAsync(...)?.IsEnabled(TenantModuleKeys.Wms) == true` (§12 I9).
- `TransitionPurchaseOrderHandler`: for `Receive`, after `EnsureAllowed`, `PurchasesDomainException(ReceiveByWms, «Este tenant recibe
  con el WMS: la orden se recibe contando en la bodega.»)` when the reader says true.
- `PurchaseOrderComposer` takes `IReceivingModeReader`; `DetailAsync` reads it once and drops `receive` from `allowedActions` when on
  (§12 I10). Summaries do not carry actions and do not change.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task ReceiveIsNotOfferedWhenTheTenantReceivesWithTheWms()     // unit; confirmed order → ["cancel"] (+ resend_email if any)
[Fact] public async Task ReceiveIsOfferedWhenTheSwitchIsOff()
[Fact] public async Task ReceivingManuallyWithTheWmsOnIs422()                       // integration; insert wms.settings row on → 422 purchases.order.receive_by_wms; order still Confirmed, no received event
[Fact] public async Task ReceivingManuallyWithTheWmsOffStillWorks()
[Fact] public async Task TheRealAdapterReadsTheMigratedWmsSettings()               // row true + module on → true; module off → false; no row → false
```

- [ ] **Step 2: RED (compile)**. - [ ] **Step 3: Implement**, then add to `sql-entre-modulos.md`: the adapter reads
  `wms.settings (tenant_id, receiving_enabled)` by name; renaming them compiles and lets the manual receive through; pinned by
  `ReceivingModeReaderTests`. - [ ] **Step 4: GREEN** by name.
- [ ] **Step 5: Commit** — `feat(purchases): block the manual receive when the tenant receives with the WMS`

### Task C2: Purchases consumes `wms.inbound.closed.v1`

**Files:**
- Create: `src/Modules/Purchases/Modules.Purchases.Application/WmsInboundClosedApplier.cs`,
  `Modules.Purchases.Infrastructure/Messaging/WmsInboundEventPayloads.cs`, `WmsInboundEventsProcessor.cs`, `WmsInboundEventsWorker.cs`,
  `Modules.Purchases.Infrastructure/PurchasesMetrics.cs`
- Modify: `PurchasesInfrastructureExtensions.cs` (`:38-39` pattern), `IPurchaseOrderEventPublisher.cs` (comment on `PurchaseOrderReceivedEvent`),
  `tests/ArchitectureTests/ArchitectureTests/MultiReplicaInventory.cs` (worker `Claimed`, metrics `PerPodByDesign`, with file:line evidence)
- Test: `tests/Modules/Purchases/Modules.Purchases.UnitTests/WmsInboundEventPayloadsTests.cs`,
  `tests/Modules/Purchases/Modules.Purchases.IntegrationTests/WmsInboundClosedConsumerTests.cs`

**Interfaces:**
- Produces: `record WmsInboundClosed(Guid TenantId, Guid InboundDocumentId, Guid PurchaseOrderId, Guid ClosedBy, DateTimeOffset ClosedAt)`;
  `enum InboundClosedOutcome { Applied, Ignored }`; `WmsInboundClosedApplier.ApplyAsync(WmsInboundClosed evt, DateTimeOffset now, CancellationToken) : Task<InboundClosedOutcome>`;
  `WmsInboundEventPayloads.TryReadClosed(string json, out WmsInboundClosed evt)` (reads the B4 names: `tenantId`, `inboundDocumentId`,
  `purchaseOrderId`, `closedBy`, `closedAt`); consumer name `purchases.wms-inbound-events`, event `wms.inbound.closed.v1`, the
  `ClaimedOutboxConsumer` of Purchases with the curve `5 s, 30 s, 5 min`; counter `qep.purchases.inbound_closed.failures` (meter
  `Qep.Purchases`) incremented on every failed attempt (§12 minor).
- Applier (§5.5, §10b.9): order not found → `Ignored` + log; `Confirmed` → `order.Receive(evt.ClosedBy, now)`,
  `PublishReceived(order, PurchaseOrderEventOrigins.WmsReceipt, now)`, audit `PurchasesAuditActions.Received` with actor `Guid.Empty`
  → `Applied`; `Received` or `Cancelled` (or any other) → `Ignored` + log (§12 Q3). Processor: effect, inbox and audit in one
  transaction, copy of `WholesaleOrderEventsProcessor.ProcessAsync` without `RetryLater`.
- The comment on `PurchaseOrderReceivedEvent` (§5.5 trap): with `origin = WmsReceipt` its lines are the **confirmed** quantities,
  not what arrived; the truth of what arrived is the WMS inbound document.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void TheClosedPayloadIsReadByName()                                     // unit; JSON as B4's InboundClosedEvent serializes it
[Fact] public void AMalformedPayloadIsNotRead()
[Fact] public async Task AClosedDocumentReceivesAConfirmedOrderWithTheCloser()        // integration; history last entry Received, member = closedBy; outbox purchases.order.received.v1 origin WmsReceipt
[Fact] public async Task ALinkedOrderShowsTheCloserNotTheWholesaler()                 // detail history name ≠ "El mayorista"
[Fact] public async Task AnAlreadyReceivedOrderIsLeftAlone()
[Fact] public async Task ACancelledOrderIsLeftAlone()
[Fact] public async Task TheSameMessageTwiceReceivesOnce()                            // drain twice; one Received history entry, one received event
[Fact] public async Task AFailingAttemptCountsInTheFailureMetric()                    // double the applier to throw once; counter 1, order still Confirmed, next drain applies
```

- [ ] **Step 2: RED (compile)**. - [ ] **Step 3: Implement**; classify both entries in `MultiReplicaInventory`.
- [ ] **Step 4: GREEN** by name, plus `dotnet test tests/ArchitectureTests/ArchitectureTests --filter "FullyQualifiedName~MultiReplicaInventoryTests"`.
- [ ] **Step 5: Commit** — `feat(purchases): receive the order when the WMS closes its inbound document`

### Task C3: The basic inventory never double-counts (§5.6.2, §12 B4)

`DocumentStockMachine.Decide` already sets a `Manual` received aside only from `ReceivedByWms` (`(None, PurchaseReceived) when IsManual`,
`DocumentStockMachine.cs:57`; a `ReceivedByWms` row falls to `Stay`, pinned by `DocumentStockMachineTests.cs:213` and
`BasicInventoryEndToEndTests.AManualOriginReceiptIsSkippedWhenTheOrderHasAWmsReceipt`). Nothing to build: one test pins the other half.

**Files:** Test: `tests/Modules/Wms/Modules.Wms.IntegrationTests/BasicInventoryEndToEndTests.cs` (one case).

- [ ] **Step 1: Write the test** `AManualReceiptWithAnOpenUnconfirmedInboundDocumentStillAdds` — open an inbound document for the order
  (seed by SQL, no receipt confirmed, no state row), publish a `Manual` received, drain → general +qty and state `Received`.
- [ ] **Step 2: Run it by name.** Expected: **PASS on the first run** (characterization of existing behavior; the evidence is the run).
- [ ] **Step 3: Commit** — `test(wms): pin that a manual receipt still adds while the inbound document is unconfirmed`

**End of Block C:** run whole, once each and one at a time: `PurchaseOrderTransitionApiTests`, `ReceivingModeReaderTests`,
`WmsInboundClosedConsumerTests`, `WmsPurchaseOrderReaderAdapterTests` (Purchases), `BasicInventoryEndToEndTests` (WMS); Purchases unit
tests whole; `ArchitectureTests` whole. **Review C:** the manual receive and `allowedActions` agree, the consumer is idempotent and never
undoes the WMS, the metric and the inventory entries.

---

## Closing (the orchestrating session, not an implementer)

- [ ] The strong review of the whole branch: a read-only subagent on the most capable model, without the implementers' context.
- [ ] The owner runs `.\scripts\test-feature.ps1` and reads its warnings; the authorizations of the table above are asked one by one.
- [ ] Merge to `develop` only with those authorizations; `docs/estado.md` and the Registro are updated on `develop` at merge time.
- [ ] Card 3Ft6shos to «Code Review» with branch, commits, what was tested and what was not. The frontend prompt (contract of §7 plus
  this plan's DTOs and codes) is handed to the owner, not written in `qep-frontend`.

## Agent decisions in this plan (pending the owner)

1. **Which line a count belongs to:** a count with `sourceLineId = null` for a variant that is in the order goes to its first line by
   position; a `sourceLineId` whose line has another variant is `422 validation.failed` on `sourceLineId` (no new code). The spec
   only says «null if not in the order» and «never B as A».
2. **Splitting a net across counts** (§12 I5 with negative deltas): `DamagedOnReceipt` and `LotMissing` are one per positive count,
   filled in server order up to the key's net. Two lots on one line fill by expiry, then code.
3. **Receivable list:** an order still `Confirmed` whose document is already `Closed` (the Purchases consumer is behind or failing) is
   dropped from the page, so that page can be shorter than `pageSize` and `totalCount` counts it.
4. **A late count is stored in the `LateCount` incident** (`raw_payload`, like a `SyncConflict`), not in `receipt_counts`; `LotMissing`
   carries its count the same way.
5. `LedgerDocument` of receiving movements is `("InboundDocument", receiptId, sourceLineId)` (§12 «para T4»), and every movement is
   `SUPPLIER(status) → dock(status)` with the same status at both ends.
6. The inbound document `version` (the one `close` sends) also goes up with every confirm and every resolution that changes its
   quantities: a supervisor who closes with a stale screen gets 412.
7. Audit resource names `wms.inbound_document` and `wms.receipt`; `reject` of a receiving incident is not behind the switch (§12 B1
   names `resolve` only).
8. Counts with photos keep the file ids in `receipt_counts.photo_file_ids`; the `IncidentEvidence` rows are created when the incident is.
