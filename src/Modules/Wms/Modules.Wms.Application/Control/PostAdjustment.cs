using System.Diagnostics;
using System.Globalization;
using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

public sealed record PostAdjustmentCommand(Guid TenantId, Guid AdjustmentId, long Version) : ICommand<AdjustmentDto>;

/// <summary>
/// Contabiliza un ajuste aprobado contra el ledger. Ruta SK (S2): la clave es <c>adjustment:{id}:post:{version}</c>, que deja el
/// filtro en <see cref="IdempotencyScope"/>. Una sola llamada al ledger por transacción (ver <see cref="IInventoryLedger"/>).
/// </summary>
public sealed class PostAdjustmentHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    IWmsUnitOfWork unitOfWork,
    IdempotencyScope scope,
    IOperationReceipts receipts,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IAdjustmentRepository adjustments,
    IWarehouseRepository warehouses,
    IInventoryLedger ledger,
    WmsCaller caller,
    IWmsEventPublisher events,
    IWmsConfirmMetrics metrics,
    AdjustmentDtoComposer composer,
    IIncidentRepository incidents,
    CountVarianceFreshness freshness,
    CrossDockShortReturns shortReturns,
    AdjustmentSerials serials,
    WmsNumberingDay numberingDay,
    IDefaultVariantProfiles defaultProfiles)
    : ICommandHandler<PostAdjustmentCommand, AdjustmentDto>
{
    public async Task<AdjustmentDto> HandleAsync(PostAdjustmentCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.AdjustmentApprove, ct: cancellationToken);
        var key = scope.Key ?? throw new InvalidOperationException("Posting an adjustment must run behind the server idempotency key.");

        var started = Stopwatch.GetTimestamp();

        // Tarjeta 991: lo que pide otra conexión va antes de la transacción. Con el candado de la estantería puesto, los demás post de la
        // bodega esperan con su conexión y el pool se agota.
        var (actorId, context) = await LoadOutsideTheTransactionAsync(command, cancellationToken);
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        if (!await unitOfWork.TryLockDocumentAsync(command.AdjustmentId, cancellationToken))
        {
            throw new ResourceConflictException(WmsErrorCodes.DocumentBusy, "Este ajuste se está procesando en este momento. Intenta de nuevo en unos segundos.");
        }

        // La lectura de afuera no decide nada: con el documento tomado se vuelve a leer y a mirar la versión y el estado.
        var adjustment = await adjustments.GetAsync(command.TenantId, command.AdjustmentId, cancellationToken)
            ?? throw WmsNotFound.Adjustment(command.AdjustmentId);
        WmsVersions.Ensure(adjustment.Version, command.Version);
        adjustment.EnsurePostable();

        var adjustmentLocation = await warehouses.GetVirtualLocationAsync(
                command.TenantId, adjustment.WarehouseId, LocationRole.Adjustment, cancellationToken)
            ?? throw new InvalidOperationException($"Warehouse '{adjustment.WarehouseId.Value}' has no ADJUSTMENT location.");

        var now = clock.UtcNow;
        var occurredAt = adjustment.OccurredAt ?? now;
        var entries = AdjustmentPosting.EntriesFor(adjustment, adjustmentLocation, occurredAt, MovementReason.Adjustment);

        // Un ajuste de conteo sólo vale con el saldo que el conteo vio: si cambió se rechaza solo (422 count_stale, ya guardado). Con el
        // saldo igual, se bloquean los saldos en el orden del ledger y se vuelve a mirar, para que nada cambie hasta el movimiento.
        var variance = await incidents.FindByAdjustmentAsync(command.TenantId, adjustment.Id, cancellationToken);
        if (variance is not null)
        {
            // Antes que count-key, el Count, las numeraciones y los saldos (orden del envío del conteo por RFID).
            await freshness.LockRackAsync(adjustment, cancellationToken);
            await freshness.EnsureFreshAsync(adjustment, variance, now, cancellationToken);
            // task-seq antes que los saldos: la devolución se numera aquí, con lo que el ajuste va a dejar.
            await ReturnWhatSurvivesTheCountAsync(adjustment, variance, now, cancellationToken);
            await freshness.LockBalancesAsync(
                adjustment, variance, [.. entries.SelectMany(entry => new[] { entry.From, entry.To })], cancellationToken);
        }

        // Spec serie §6.7: las series de cada línea (las desconocidas de un alta se registran en ADJUSTMENT) y el ledger las bloquea y verifica.
        // Va después del conteo: su rechazo por saldo vencido se guarda antes del throw y no debe llevarse una serie registrada a medias. Las
        // claves no cambian con las series, así que los saldos que el conteo bloqueó son los mismos.
        var serialUnitIds = await serials.ResolveForPostingAsync(adjustment, adjustmentLocation, cancellationToken);
        if (serialUnitIds.Count > 0)
        {
            entries = AdjustmentPosting.EntriesFor(adjustment, adjustmentLocation, occurredAt, MovementReason.Adjustment, serialUnitIds);
        }

        // El ledger vuelve a validar la ventana de occurredAt: un ajuste propuesto hace 29 días puede estar fuera al contabilizarse.
        var posting = await ledger.PostAsync(
            new LedgerBatch(command.TenantId, Guid.CreateVersion7(), key, new LedgerActor(actorId, LedgerActorType.Human, null), entries),
            cancellationToken);

        adjustment.MarkPosted(posting.BatchId, now);

        // La CountVariance que este ajuste cierra se resuelve en la misma transacción, con el lote del ledger.
        if (variance is not null)
        {
            variance.ResolveByAdjustment(posting.BatchId, actorId, adjustment.Number, now);
        }

        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            AdjustmentPosted,
            Resources.Adjustment,
            adjustment.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["ownerId"] = adjustment.OwnerId.Value.ToString(),
                ["number"] = adjustment.Number,
                ["batchId"] = posting.BatchId.ToString(),
                ["lineCount"] = adjustment.Lines.Count.ToString(CultureInfo.InvariantCulture),
            },
            now);
        events.PublishAdjustmentPosted(adjustment, now);

        var dto = await composer.ComposeAsync(adjustment, null, context, cancellationToken);
        receipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        metrics.RecordConfirmDuration(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return dto;
    }

    private async Task<(Guid ActorId, AdjustmentDtoContext Context)> LoadOutsideTheTransactionAsync(
        PostAdjustmentCommand command, CancellationToken cancellationToken)
    {
        var adjustment = await adjustments.FindAsync(command.TenantId, command.AdjustmentId, cancellationToken)
            ?? throw WmsNotFound.Adjustment(command.AdjustmentId);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.AdjustmentApprove, adjustment.OwnerId.Value, adjustment.WarehouseId.Value, cancellationToken);
        WmsVersions.Ensure(adjustment.Version, command.Version);
        adjustment.EnsurePostable();

        var actorId = await caller.RequireAsync(command.TenantId, cancellationToken);
        // El huso, para numerar el conteo nuevo de un ajuste vencido: el reloj de la empresa recuerda su respuesta en esta petición.
        await numberingDay.OfAsync(command.TenantId, clock.UtcNow, cancellationToken);
        await defaultProfiles.EnsureAsync(
            command.TenantId, [.. adjustment.Lines.Select(line => line.VariantId).Distinct()], cancellationToken);
        return (actorId, await composer.LoadContextAsync(adjustment, cancellationToken));
    }

    /// <summary>
    /// Riesgo T8 R-a (owner, 2026-12-04): un conteo del muelle con diferencia no devuelve lo que una línea corta de un <c>CrossDock</c> declaró y sí
    /// estaba; lo decide este ajuste. Lo que siga <c>Available</c> y sin reserva en el muelle después de contabilizarlo vuelve con la misma regla del
    /// conteo sin diferencia (<see cref="CrossDockShortReturns"/>), sobre las novedades que el conteo resolvió con esta <c>CountVariance</c> como
    /// madre. El saldo todavía no tiene el ajuste: lo que sus líneas mueven en esa clave se suma aparte.
    /// </summary>
    private async Task ReturnWhatSurvivesTheCountAsync(
        Adjustment adjustment, Incident variance, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (variance.SourceTaskId is not { } countId || variance.LocationId is not { } location || variance.VariantId is not { } variant)
        {
            return;
        }

        var verified = (await incidents.ListVerifiedByAsync(adjustment.TenantId, countId, cancellationToken))
            .Where(incident => incident.ParentIncidentId == variance.Id && incident.LocationId == location && incident.VariantId == variant)
            .ToList();
        if (verified.Count == 0)
        {
            return;
        }

        var pending = adjustment.Lines
            .Where(line => line.Status == StockStatus.Available && line.LocationId == location && line.VariantId == variant && line.LotId == variance.LotId)
            .Sum(line => line.QuantityDelta);
        await shortReturns.ReturnFoundAsync(
            adjustment.TenantId,
            new StockKey(variance.OwnerId.Value, location.Value, variant, variance.LotId?.Value, StockStatus.Available),
            verified,
            pending,
            now,
            cancellationToken);
    }
}
