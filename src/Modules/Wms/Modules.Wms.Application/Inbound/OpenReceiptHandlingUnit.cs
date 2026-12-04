using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Inventory;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary>Cuerpo de <c>POST /receipts/{id}/handling-units</c> (T3b §6.1): <c>Box</c> o <c>Pallet</c>. Ruta IK.</summary>
public sealed record OpenReceiptHandlingUnitRequest(string? Kind) : IIdempotentRequest;

public sealed record OpenReceiptHandlingUnitCommand(Guid TenantId, Guid ReceiptId, string Kind) : ICommand<HandlingUnitDto>
{
    public static OpenReceiptHandlingUnitCommand From(Guid tenantId, Guid receiptId, OpenReceiptHandlingUnitRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, receiptId, request.Kind ?? string.Empty);
    }
}

public sealed class OpenReceiptHandlingUnitValidator : AbstractValidator<OpenReceiptHandlingUnitCommand>
{
    public OpenReceiptHandlingUnitValidator() =>
        RuleFor(command => command.Kind)
            .Must(kind => Enum.GetNames<HandlingUnitKind>().Contains(kind, StringComparer.Ordinal))
            .WithMessage($"The kind must be one of: {string.Join(", ", Enum.GetNames<HandlingUnitKind>())}.");
}

/// <summary>
/// Abre una caja o un palet en la recepción (spec T3b §6.1, D-2). Ruta IK, <c>wms.receipt.perform</c>. Toma el candado bloqueante de la fila
/// de la recepción (el de T3a B2, como un conteo), exige <c>Counting</c> y la orden recibible, y crea la placa <c>Building</c> en el muelle
/// de la bodega del documento con el dueño del documento. No toca el ledger: lo contado entra al saldo de la placa al confirmar.
/// </summary>
public sealed class OpenReceiptHandlingUnitHandler(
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
    IHandlingUnitRepository units,
    HandlingUnitDtoComposer composer,
    IValidator<OpenReceiptHandlingUnitCommand> validator)
    : ICommandHandler<OpenReceiptHandlingUnitCommand, HandlingUnitDto>
{
    public async Task<HandlingUnitDto> HandleAsync(OpenReceiptHandlingUnitCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.ReceiptPerform, ct: cancellationToken);
        await gate.EnsureEnabledAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        _ = scope.Key ?? throw new InvalidOperationException("Opening a receipt handling unit must run behind the idempotency key.");
        var member = await caller.RequireAsync(command.TenantId, cancellationToken);
        var kind = Enum.Parse<HandlingUnitKind>(command.Kind);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (!await receipts.LockAsync(command.TenantId, command.ReceiptId, cancellationToken))
        {
            throw WmsNotFound.Receipt(command.ReceiptId);
        }

        var receipt = await receipts.GetAsync(command.TenantId, command.ReceiptId, cancellationToken)
            ?? throw WmsNotFound.Receipt(command.ReceiptId);
        var document = await documents.GetAsync(command.TenantId, receipt.InboundDocumentId, cancellationToken)
            ?? throw WmsNotFound.InboundDocument(receipt.InboundDocumentId);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.ReceiptPerform, document.OwnerId, document.WarehouseId, cancellationToken);
        receipt.EnsureCounting();

        var order = await orders.GetAsync(command.TenantId, document.SourceId, cancellationToken);
        if (order is not { Status: WmsPurchaseOrderStatus.Confirmed })
        {
            throw new WmsDomainException(
                WmsErrorCodes.InboundSourceNotReceivable, "La orden de compra ya no se puede recibir: no está confirmada.");
        }

        var dock = await incidents.DockOfAsync(document, cancellationToken)
            ?? throw new WmsDomainException(
                WmsErrorCodes.InboundWarehouseWithoutDock, "La bodega no tiene un muelle de recepción: configúralo antes de recibir.");

        var now = clock.UtcNow;
        var unit = HandlingUnit.OpenForReceipt(
            command.TenantId, document.WarehouseId, document.OwnerId, dock.Value, kind, receipt.Id, member, now);
        units.Add(unit);
        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            HandlingUnitOpened,
            Resources.HandlingUnit,
            unit.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["code"] = unit.Code,
                ["kind"] = unit.Kind.ToString(),
                ["receiptId"] = receipt.Id.ToString(),
                ["inboundDocumentId"] = document.Id.ToString(),
            },
            now);

        await unitOfWork.FlushAsync(cancellationToken);
        var dto = (await composer.ComposeAsync(
            command.TenantId,
            [unit],
            null,
            cancellationToken,
            new HandlingUnitReceiptOrigin(receipt.Id, document.Id, document.SourceNumber)))[0];
        operationReceipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }
}
