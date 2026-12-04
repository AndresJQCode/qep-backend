using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

public sealed record DiscardReceiptCommand(Guid TenantId, Guid ReceiptId, long Version) : ICommand<ReceiptDto>;

/// <summary>
/// Descarta la recepción en conteo (spec T3a §6.7): los conteos quedan para la historia y sus placas <c>Building</c> se cierran (T3b §6.5).
/// Mismo orden de bloqueos que
/// <c>confirm</c> (documento, luego la fila de la recepción). Una recepción ya descartada o confirmada responde
/// <c>wms.receipt.not_counting</c>; la versión vieja, 412. No es una ruta idempotente: repetirla es una acción nueva y falla por versión.
/// </summary>
public sealed class DiscardReceiptHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    ReceivingGate gate,
    IWmsUnitOfWork unitOfWork,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IReceiptRepository receipts,
    IInboundDocumentRepository documents,
    IHandlingUnitRepository units,
    ReceiptComposer composer)
    : ICommandHandler<DiscardReceiptCommand, ReceiptDto>
{
    public async Task<ReceiptDto> HandleAsync(DiscardReceiptCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.ReceiptManage, ct: cancellationToken);
        await gate.EnsureEnabledAsync(command.TenantId, cancellationToken);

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

        var receipt = await receipts.GetAsync(command.TenantId, command.ReceiptId, cancellationToken)
            ?? throw WmsNotFound.Receipt(command.ReceiptId);
        var document = await documents.GetAsync(command.TenantId, documentId, cancellationToken)
            ?? throw WmsNotFound.InboundDocument(documentId);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.ReceiptManage, document.OwnerId, document.WarehouseId, cancellationToken);
        WmsVersions.Ensure(receipt.Version, command.Version);

        var now = clock.UtcNow;
        receipt.Discard(now);

        // T3b §5.1: las placas que la recepción armó se sellan con ella. Una vacía se cierra; una que ya recibió saldo (un conteo tardío aceptado
        // con la recepción todavía contando) queda Active: una placa Closed con stock es la anti-meta del spec.
        await ReceiptHandlingUnitSeal.SealAsync(units, command.TenantId, receipt.Id, now, cancellationToken);
        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            ReceiptDiscarded,
            Resources.Receipt,
            receipt.Id.ToString(),
            new Dictionary<string, string?> { ["inboundDocumentId"] = document.Id.ToString(), ["sourceNumber"] = document.SourceNumber },
            now);

        await unitOfWork.FlushAsync(cancellationToken);
        var dto = await composer.ComposeAsync(receipt, document, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }
}
