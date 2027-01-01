using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

public sealed record ResolveIncidentCommand(
    Guid TenantId, Guid IncidentId, long Version, string Resolution, string? Note, string? LotCode = null, DateOnly? ExpiresOn = null)
    : ICommand<IncidentResolutionDto>
{
    public static ResolveIncidentCommand From(Guid tenantId, Guid incidentId, ResolveIncidentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Una resolución ausente llega null: se vuelve vacía para que la atrape el validador.
        return new(tenantId, incidentId, request.Version, request.Resolution ?? string.Empty, request.Note, request.LotCode, request.ExpiresOn);
    }
}

/// <summary>La resolución es un nombre del enum y la nota es texto libre: el dominio ya valida, pero con un código; el validador da
/// el campo. Qué resolución admite cada tipo lo decide el dominio con el catálogo.</summary>
public sealed class ResolveIncidentValidator : AbstractValidator<ResolveIncidentCommand>
{
    public ResolveIncidentValidator()
    {
        RuleFor(command => command.Resolution)
            .Must(resolution => Enum.GetNames<IncidentResolution>().Contains(resolution, StringComparer.Ordinal))
            .WithMessage($"The resolution must be one of: {string.Join(", ", Enum.GetNames<IncidentResolution>())}.");
        RuleFor(command => command.Note)
            .Must(note => note is null || note.Trim().Length <= Incident.NoteMaxLength)
            .WithMessage($"The note has at most {Incident.NoteMaxLength} characters.")
            .MustNotHaveNullCharacter("La nota");
        RuleFor(command => command.LotCode)
            .Must(code => code is null || code.Trim().Length <= Lot.CodeMaxLength)
            .WithMessage($"The lot code has at most {Lot.CodeMaxLength} characters.")
            .MustNotHaveNullCharacter("El código del lote");
    }
}

/// <summary>
/// Resuelve una novedad (spec 2026-11-26 §8.4 y §8.5). Ruta SK (S2): la clave es <c>incident:{id}:resolve:{version}</c>. <c>Accept</c>
/// no mueve nada. <c>AcceptIntoStock</c> de un <c>SyncConflict</c> repite el movimiento de la línea por lo encontrado, con el
/// supervisor como actor (DA-48): la tarea no se toca (por eso no se bloquea), y el movimiento y la resolución se confirman en la
/// misma transacción. Quien reportó no acepta en el stock su propia novedad (DA-17, DA-47; se comparan membresías). Una sola llamada
/// al ledger por transacción.
/// </summary>
public sealed class ResolveIncidentHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    WmsCaller caller,
    IWmsUnitOfWork unitOfWork,
    IdempotencyScope scope,
    IOperationReceipts receipts,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IIncidentRepository incidents,
    IWarehouseTaskRepository tasks,
    IVariantProfileRepository profiles,
    IInventoryLedger ledger,
    ReceivingGate gate,
    ReceivingIncidentResolver receivingResolver,
    IOutboundOrderRepository outboundOrders,
    OutboundOrderAdjuster adjuster,
    HandlingUnitPutawayMover handlingUnitMover,
    IValidator<ResolveIncidentCommand> validator)
    : ICommandHandler<ResolveIncidentCommand, IncidentResolutionDto>
{
    public async Task<IncidentResolutionDto> HandleAsync(ResolveIncidentCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.DiscrepancyResolve, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var key = scope.Key ?? throw new InvalidOperationException("Resolving an incident must run behind the server idempotency key.");
        var resolution = Enum.Parse<IncidentResolution>(command.Resolution);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        if (!await unitOfWork.TryLockDocumentAsync(command.IncidentId, cancellationToken))
        {
            throw new ResourceConflictException(
                WmsErrorCodes.DocumentBusy, "Esta novedad se está procesando en este momento. Intenta de nuevo en unos segundos.");
        }

        var incident = await incidents.GetAsync(command.TenantId, command.IncidentId, cancellationToken)
            ?? throw WmsNotFound.Incident(command.IncidentId);
        await authorization.EnsureAsync(
            executionContext,
            command.TenantId,
            WmsPermissions.DiscrepancyResolve,
            incident.OwnerId.Value,
            incident.WarehouseId.Value,
            cancellationToken);
        WmsVersions.Ensure(incident.Version, command.Version);

        var member = await caller.RequireAsync(command.TenantId, cancellationToken);
        incident.EnsureNotSelfResolution(resolution, member);
        // Antes del ledger: una novedad que no admite la resolución no debe llegar a mover stock, y deshacerlo sería trabajo tirado.
        incident.EnsureCanResolve(resolution);

        var now = clock.UtcNow;
        Guid? batchId = null;
        if (IncidentCatalog.IsReceiving(incident.Type))
        {
            // Novedades de recepción (spec T3a §12 B1): con la recepción apagada no se resuelven, y su camino (ledger, documento y
            // lotes) es otro que el del conflicto de sincronización de T2.
            await gate.EnsureEnabledAsync(command.TenantId, cancellationToken);
            batchId = await receivingResolver.ApplyAsync(
                incident, resolution, member, command.Note, command.LotCode, command.ExpiresOn, key, now, cancellationToken);
        }
        else if (resolution == IncidentResolution.AcceptIntoStock)
        {
            batchId = await MoveIntoStockAsync(incident, member, key, now, cancellationToken);
        }
        else if (incident.Type == IncidentType.OrderChanged && resolution == IncidentResolution.Adjust)
        {
            // T7 §5.5 (D-5): rehace la foto con las líneas que la novedad vio en Quotations.
            await adjuster.AdjustAsync(incident, member, key, now, cancellationToken);
        }
        else if (incident.Type == IncidentType.OrderChanged)
        {
            await AcceptOrderChangeAsync(incident, now, cancellationToken);
        }

        incident.Resolve(resolution, member, command.Note, batchId, now);
        var changed = new Dictionary<string, string?>
        {
            ["ownerId"] = incident.OwnerId.Value.ToString(),
            ["number"] = incident.Number,
            ["type"] = incident.Type.ToString(),
            ["resolution"] = resolution.ToString(),
        };
        if (batchId is { } batch)
        {
            changed["batchId"] = batch.ToString();
        }

        if (incident.ResolutionNote is { } note)
        {
            changed["note"] = note;
        }

        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            IncidentResolved,
            Resources.Incident,
            incident.Id.ToString(),
            changed,
            now);

        var dto = new IncidentResolutionDto(batchId, []);
        receipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }

    // Spec T7 §5.5: Accept de un OrderChanged deja la foto como está y guarda la versión vista en el pedido de salida (trazabilidad, no criterio:
    // el siguiente finish compara contra las líneas que la novedad guardó). El candado del documento va después del de la novedad, como toda
    // ruta que toca el pedido de salida.
    private async Task AcceptOrderChangeAsync(Incident incident, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (incident.SourceTaskId is not { } taskId
            || await tasks.FindOriginAsync(incident.TenantId, taskId, cancellationToken)
                is not { SourceType: TaskSourceType.OutboundOrder, SourceId: { } outboundOrderId }
            || await outboundOrders.FindSourceOrderIdAsync(incident.TenantId, outboundOrderId, cancellationToken) is not { } orderId)
        {
            return;
        }

        await unitOfWork.LockAsync($"inventory-document:{InventoryDocumentTypes.Order}:{orderId:N}", cancellationToken);
        var order = await outboundOrders.GetAsync(incident.TenantId, outboundOrderId, cancellationToken);
        if (order is not null && OrderChangedSnapshot.FromJson(incident.RawPayload) is { } seen)
        {
            order.AcceptSourceVersion(seen.OrderVersion, now);
        }
    }

    // La acción rechazada por el lease perdido, aplicada como movimiento del supervisor: (dueño, ubicación, variante, lote, estado) →
    // (dueño, destino de la línea, ...) por lo encontrado. El destino se lee sin cargar la tarea: nadie la bloquea ni la modifica.
    private async Task<Guid> MoveIntoStockAsync(
        Incident incident, Guid member, string key, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var lineId = incident.SourceTaskLineId;
        // Serializa las resoluciones de una misma línea antes de leer lo que falta: dos novedades de la línea pasarían el tope a la vez.
        // Orden de bloqueos (extiende la decisión 27): ... → task-line → saldos (ledger). Esta ruta no toma operario, tarea ni count-key.
        if (lineId is { } lockedLine)
        {
            await unitOfWork.LockAsync($"task-line:{lockedLine:D}", cancellationToken);
        }

        var facts = lineId is { } id
            ? await IncidentDtoComposer.ReadFactsAsync(tasks, profiles, incident, id, cancellationToken)
            : AcceptIntoStockFacts.None;

        // T6 §5.10 (V-11): el motivo propio, para que el supervisor sepa qué hacer antes de volver a resolver.
        if (facts.LineTaskStillCarriesAllocation)
        {
            throw new WmsDomainException(
                WmsErrorCodes.IncidentResolutionNotAllowed,
                "La tarea sigue abierta: cancela la línea o espera a que cierre, y vuelve a resolver.");
        }

        if (!IncidentResolutionRules.CanAcceptIntoStock(incident, facts))
        {
            throw new WmsDomainException(
                WmsErrorCodes.IncidentResolutionNotAllowed, "Esta novedad no tiene un movimiento seguro que aplicar: sólo se rechaza.");
        }

        var destination = facts.LineDestination;

        var owner = incident.OwnerId.Value;
        // La hora del escaneo si el ledger todavía la admite (ventana de 30 días); si no, la de la decisión del supervisor.
        var occurredAt = incident.ReportedAt >= now.AddDays(-LedgerEntryRules.MaxPastDays) ? incident.ReportedAt : now;

        // T4b §5.6: el confirm de una línea de placa se repite entero (mismo destino, misma comprobación de lista). Si la placa ya no está
        // lista, 422 wms.task.handling_unit_not_ready al supervisor y nada se mueve.
        if (incident.VariantId is null && incident.HandlingUnitId is { } unitId)
        {
            var locked = await handlingUnitMover.LockReadyAsync(incident.TenantId, unitId, incident.LocationId!.Value.Value, cancellationToken);
            return (await handlingUnitMover.MoveToBinAsync(
                incident.TenantId,
                owner,
                locked,
                destination!.Value,
                new LedgerDocument("Incident", incident.Id, lineId),
                null,
                occurredAt,
                new LedgerActor(member, LedgerActorType.Human, null),
                key,
                cancellationToken)).BatchId;
        }

        var lot = incident.LotId?.Value;
        var status = incident.StockStatus!.Value;
        var variant = incident.VariantId!.Value;
        var entry = new LedgerEntry(
            new StockKey(owner, incident.LocationId!.Value.Value, variant, lot, status),
            new StockKey(owner, destination!.Value, variant, lot, TaskTypePolicy.DestinationStatus(facts.LineTaskType, status)),
            incident.ActualQty!.Value,
            null,
            TaskTypePolicy.MovementReasonOf(facts.LineTaskType),
            new LedgerDocument("Incident", incident.Id, lineId),
            occurredAt);
        var posting = await ledger.PostAsync(
            new LedgerBatch(
                incident.TenantId, Guid.CreateVersion7(), key, new LedgerActor(member, LedgerActorType.Human, null), [entry]),
            cancellationToken);
        return posting.BatchId;
    }
}
