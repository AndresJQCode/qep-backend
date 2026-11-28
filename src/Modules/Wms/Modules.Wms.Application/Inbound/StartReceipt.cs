using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inbound;

namespace Modules.Wms.Application;

/// <summary><c>Created</c> distingue el 201 (recepción nueva) del 200 (la que ya estaba en conteo).</summary>
public sealed record StartedReceipt(ReceiptDto Receipt, bool Created);

public sealed record StartReceiptCommand(Guid TenantId, Guid DocumentId) : ICommand<StartedReceipt>;

/// <summary>
/// Arranca la recepción <c>Counting</c> de un documento o devuelve la que ya está (spec T3a §6.2, §12 I2). Ruta IK. Toma el candado
/// bloqueante del documento (la misma clave que <c>TryLockDocumentAsync</c>: confirmar, cerrar y descartar del mismo documento dan
/// <c>wms.document.busy</c>, y dos celulares que arrancan a la vez esperan en vez de fallar). Al arrancar refresca la variante de las
/// líneas de una orden vinculada que la ganaron después de confirmarse.
/// </summary>
public sealed class StartReceiptHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    ReceivingGate gate,
    WmsCaller caller,
    IWmsUnitOfWork unitOfWork,
    IOperationReceipts operationReceipts,
    IClock clock,
    IInboundDocumentRepository documents,
    IReceiptRepository receipts,
    IWmsPurchaseOrderReader orders,
    IVariantProfileRepository profiles,
    ReceiptComposer composer)
    : ICommandHandler<StartReceiptCommand, StartedReceipt>
{
    public async Task<StartedReceipt> HandleAsync(StartReceiptCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.ReceiptPerform, ct: cancellationToken);
        await gate.EnsureEnabledAsync(command.TenantId, cancellationToken);
        var member = await caller.RequireAsync(command.TenantId, cancellationToken);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync(command.DocumentId.ToString("D"), cancellationToken);

        var document = await documents.GetAsync(command.TenantId, command.DocumentId, cancellationToken)
            ?? throw WmsNotFound.InboundDocument(command.DocumentId);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.ReceiptPerform, document.OwnerId, document.WarehouseId, cancellationToken);
        document.EnsureOpen();

        var order = await orders.GetAsync(command.TenantId, document.SourceId, cancellationToken);
        if (order is not { Status: WmsPurchaseOrderStatus.Confirmed })
        {
            throw new WmsDomainException(
                WmsErrorCodes.InboundSourceNotReceivable, "La orden de compra ya no se puede recibir: no está confirmada.");
        }

        var counting = await receipts.FindCountingAsync(command.TenantId, command.DocumentId, cancellationToken);
        if (counting is not null)
        {
            var current = await composer.ComposeAsync(counting, document, cancellationToken);
            operationReceipts.Record(current);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return new StartedReceipt(current, Created: false);
        }

        var gained = order.Lines
            .Where(line => line.VariantId is not null
                && document.Lines.Any(candidate => candidate.SourceLineId == line.LineId && candidate.VariantId is null))
            .ToDictionary(line => line.LineId, line => line.VariantId!.Value);
        document.RefreshVariants(gained);
        foreach (var variantId in gained.Values.Distinct())
        {
            await profiles.GetOrCreateDefaultAsync(command.TenantId, variantId, cancellationToken);
        }

        var receipt = Receipt.Start(command.TenantId, document.Id, member, clock.UtcNow);
        receipts.Add(receipt);
        await unitOfWork.FlushAsync(cancellationToken);
        var dto = await composer.ComposeAsync(receipt, document, cancellationToken);
        operationReceipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new StartedReceipt(dto, Created: true);
    }
}
