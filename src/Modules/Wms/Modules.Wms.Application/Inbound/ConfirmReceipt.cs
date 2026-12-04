using System.Diagnostics;
using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Inventory;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>Cuerpo de <c>confirm</c> y <c>discard</c>: la versión de la recepción que el supervisor leyó (412 si cambió, por ejemplo
/// porque un celular tardó y se cerró otra).</summary>
public sealed record ReceiptVersionRequest(long Version) : IVersionedRequest;

/// <summary><c>BatchId</c> es el lote del ledger, nulo si todo lo contado era «lote desconocido» y nada entró al stock. <c>IncidentIds</c>
/// son las novedades que abrió la confirmación (de más, no esperado, dañado y lote faltante). <c>HandlingUnits</c> (T3b §6.3) son las placas
/// de la recepción, ya <c>Active</c> (con saldo) o <c>Closed</c> (vacías), para que la app sepa qué etiquetas siguen vigentes.</summary>
public sealed record ReceiptConfirmationDto(
    Guid ReceiptId, long Version, Guid? BatchId, IReadOnlyList<Guid> IncidentIds, IReadOnlyList<ReceiptHandlingUnitDto> HandlingUnits);

public sealed record ConfirmReceiptCommand(Guid TenantId, Guid ReceiptId, long Version) : ICommand<ReceiptConfirmationDto>;

/// <summary>
/// Confirma la recepción: lo contado entra al ledger (spec T3a §6.3, §5.6.3, §12 B2, I1, I6, I7, Q2). Ruta SK
/// (<c>receipt:{id}:confirm:{version}</c>). Orden de bloqueos: documento (<c>TryLockDocumentAsync</c>, <c>wms.document.busy</c>) →
/// fila de la recepción (bloqueante: suma lo que esté guardado en ese momento, aunque la pantalla no lo haya visto) →
/// <c>inventory-document</c> → numeración → lotes → saldos. Un solo llamado al ledger por transacción.
/// </summary>
public sealed class ConfirmReceiptHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    ReceivingGate gate,
    WmsCaller caller,
    IWmsUnitOfWork unitOfWork,
    IdempotencyScope scope,
    IOperationReceipts operationReceipts,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IReceiptRepository receipts,
    IInboundDocumentRepository documents,
    IWmsPurchaseOrderReader orders,
    ReceivingIncidents incidents,
    ReceivingStockPoster poster,
    IHandlingUnitRepository units,
    IWmsConfirmMetrics metrics)
    : ICommandHandler<ConfirmReceiptCommand, ReceiptConfirmationDto>
{
    public async Task<ReceiptConfirmationDto> HandleAsync(ConfirmReceiptCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.ReceiptManage, ct: cancellationToken);
        await gate.EnsureEnabledAsync(command.TenantId, cancellationToken);
        var key = scope.Key ?? throw new InvalidOperationException("Confirming a receipt must run behind the server idempotency key.");
        var member = await caller.RequireAsync(command.TenantId, cancellationToken);
        var started = Stopwatch.GetTimestamp();

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var documentId = await receipts.FindDocumentIdAsync(command.TenantId, command.ReceiptId, cancellationToken)
            ?? throw WmsNotFound.Receipt(command.ReceiptId);
        if (!await unitOfWork.TryLockDocumentAsync(documentId, cancellationToken))
        {
            throw new ResourceConflictException(
                WmsErrorCodes.DocumentBusy, "Este documento se está procesando en este momento. Intenta de nuevo en unos segundos.");
        }

        if (!await receipts.LockAsync(command.TenantId, command.ReceiptId, cancellationToken))
        {
            throw WmsNotFound.Receipt(command.ReceiptId);
        }

        // Después del candado de la fila: lo que se lee es lo que dejó quien confirmó o contó antes.
        var receipt = await receipts.GetAsync(command.TenantId, command.ReceiptId, cancellationToken)
            ?? throw WmsNotFound.Receipt(command.ReceiptId);
        var document = await documents.GetAsync(command.TenantId, documentId, cancellationToken)
            ?? throw WmsNotFound.InboundDocument(documentId);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.ReceiptManage, document.OwnerId, document.WarehouseId, cancellationToken);
        WmsVersions.Ensure(receipt.Version, command.Version);
        receipt.EnsureCounting();

        var order = await orders.GetAsync(command.TenantId, document.SourceId, cancellationToken);
        if (order is not { Status: WmsPurchaseOrderStatus.Confirmed })
        {
            throw new WmsDomainException(
                WmsErrorCodes.InboundSourceNotReceivable, "La orden de compra ya no se puede recibir: no está confirmada.");
        }

        if (await incidents.DockOfAsync(document, cancellationToken) is null)
        {
            throw new WmsDomainException(
                WmsErrorCodes.InboundWarehouseWithoutDock, "La bodega no tiene un muelle de recepción: configúralo antes de recibir.");
        }

        var counts = (await receipts.ListCountsAsync(command.TenantId, receipt.Id, cancellationToken)).Select(count => count.ToCounted()).ToList();
        // Una recepción sin nada neto contado no tiene qué asentar: las correcciones que la dejaron en cero no cuentan.
        if (!ReceiptTally.Sum(counts).Values.Any(net => net > 0))
        {
            throw new WmsDomainException(WmsErrorCodes.ReceiptEmpty, "La recepción no tiene nada contado: cuenta algo antes de confirmar.");
        }

        var now = clock.UtcNow;
        var posting = await poster.PostAsync(
            document,
            receipt.Id,
            counts,
            new LedgerActor(member, LedgerActorType.Human, null),
            key,
            member,
            now,
            new PutawaySource(Modules.Wms.Domain.Tasks.TaskSourceType.Receipt, receipt.Id),
            cancellationToken);
        receipt.Confirm(member, now);
        var handlingUnits = await SealHandlingUnitsAsync(command.TenantId, receipt.Id, now, cancellationToken);

        var changed = new Dictionary<string, string?>
        {
            ["inboundDocumentId"] = document.Id.ToString(),
            ["sourceNumber"] = document.SourceNumber,
            ["incidents"] = posting.Incidents.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (posting.BatchId is { } batch)
        {
            changed["batchId"] = batch.ToString();
        }

        auditRecorder.Record(
            command.TenantId, executionContext.SubjectId, WmsActorType.Human, ReceiptConfirmed, Resources.Receipt, receipt.Id.ToString(), changed, now);

        var dto = new ReceiptConfirmationDto(
            receipt.Id, receipt.Version, posting.BatchId, [.. posting.Incidents.Select(incident => incident.Id)], handlingUnits);
        operationReceipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        metrics.RecordConfirmDuration(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return dto;
    }

    // T3b §5.6: después del ledger, cada placa que se armaba queda Active si el ledger le dejó saldo o Closed si quedó vacía. El saldo se
    // lee en esta transacción (ve lo que el ledger acaba de escribir). Las que tienen saldo ya las bloqueó el ledger; una vacía no estuvo en
    // el lote y su fila se escribe al guardar: el candado del documento serializa a quien pueda tocarla (confirmar, descartar, contar).
    private async Task<IReadOnlyList<ReceiptHandlingUnitDto>> SealHandlingUnitsAsync(
        Guid tenantId, Guid receiptId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var listed = await ReceiptComposer.ListHandlingUnitsAsync(units, tenantId, receiptId, cancellationToken);
        var building = listed.Where(unit => unit.Status == HandlingUnitStatus.Building).Select(unit => unit.Id).ToList();
        if (building.Count == 0)
        {
            return [.. listed.Select(ReceiptComposer.ToDto)];
        }

        var withStock = (await units.ListContentsAsync(tenantId, building, cancellationToken))
            .Select(content => content.HandlingUnitId)
            .ToHashSet();
        var sealedUnits = new Dictionary<Guid, HandlingUnit>();
        foreach (var unitId in building)
        {
            var unit = await units.GetAsync(tenantId, unitId, cancellationToken)
                ?? throw new InvalidOperationException($"The receipt handling unit {unitId} vanished inside the confirmation.");
            unit.SealAfterReceipt(withStock.Contains(unitId), now);
            sealedUnits[unitId] = unit;
        }

        return [.. listed.Select(unit => ReceiptComposer.ToDto(sealedUnits.GetValueOrDefault(unit.Id) ?? unit))];
    }
}
