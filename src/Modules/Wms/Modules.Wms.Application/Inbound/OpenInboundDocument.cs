using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;
using static Modules.Wms.Application.WmsAuditActions;

namespace Modules.Wms.Application;

/// <summary><c>Created</c> distingue el 201 (documento nuevo) del 200 (el que ya estaba abierto).</summary>
public sealed record OpenedInboundDocument(InboundDocumentDto Document, bool Created);

public sealed record OpenInboundDocumentCommand(Guid TenantId, string SourceType, Guid SourceId, Guid WarehouseId)
    : ICommand<OpenedInboundDocument>
{
    public static OpenInboundDocumentCommand From(Guid tenantId, OpenInboundDocumentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Un tipo ausente llega null: se vuelve vacío para que lo atrape el validador.
        return new(tenantId, request.SourceType ?? string.Empty, request.SourceId, request.WarehouseId);
    }
}

/// <summary>Sólo las órdenes de compra se reciben en T3a (spec §5.2).</summary>
public sealed class OpenInboundDocumentValidator : AbstractValidator<OpenInboundDocumentCommand>
{
    public OpenInboundDocumentValidator()
    {
        RuleFor(command => command.SourceType)
            .Must(type => type == InboundSourceTypes.PurchaseOrder)
            .WithMessage($"The source type must be {InboundSourceTypes.PurchaseOrder}.");
        RuleFor(command => command.SourceId).NotEmpty();
        RuleFor(command => command.WarehouseId).NotEmpty();
    }
}

/// <summary>
/// Abre el documento de entrada de una orden de compra (spec T3a §6.1, §5.2, §5.6.3, §12 B1, I1, I2). Ruta IK. Orden: permiso →
/// compuerta → validación → provisión del Self → transacción → candado bloqueante por orden (dos celulares que abren a la vez: el
/// segundo espera y recibe el documento abierto) → documento abierto (en cualquier bodega) → si no hay, reglas de la orden y creación.
/// </summary>
public sealed class OpenInboundDocumentHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    ReceivingGate gate,
    WmsCaller caller,
    IWmsProvisioner provisioner,
    IWmsUnitOfWork unitOfWork,
    IOperationReceipts receipts,
    IWmsAuditRecorder auditRecorder,
    IClock clock,
    IOwnerRepository owners,
    IWarehouseRepository warehouses,
    IWmsPurchaseOrderReader orders,
    IInboundDocumentRepository documents,
    IDocumentStockStates stockStates,
    IVariantProfileRepository profiles,
    InboundDocumentComposer composer,
    IValidator<OpenInboundDocumentCommand> validator)
    : ICommandHandler<OpenInboundDocumentCommand, OpenedInboundDocument>
{
    public async Task<OpenedInboundDocument> HandleAsync(OpenInboundDocumentCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.ReceiptPerform, ct: cancellationToken);
        await gate.EnsureEnabledAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var member = await caller.RequireAsync(command.TenantId, cancellationToken);

        // S5: el Self lo escribe sólo el provisioner, que abre su propia transacción sobre el mismo contexto: va antes de la de aquí.
        await provisioner.EnsureAsync(command.TenantId, cancellationToken);
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync($"inbound-source:{command.SourceType}:{command.SourceId:N}", cancellationToken);
        // Candado de tenant compartido con «apagar la recepción»: y se vuelve a mirar la compuerta ya con él, porque la de arriba pudo
        // leerse justo antes de que un PUT la apagara. Sin esto quedaba un documento Open con la recepción apagada.
        await unitOfWork.LockAsync(ReceivingGate.ToggleLockKey(command.TenantId), cancellationToken);
        await gate.EnsureEnabledAsync(command.TenantId, cancellationToken);

        var existing = await documents.FindOpenBySourceAsync(command.TenantId, command.SourceType, command.SourceId, cancellationToken);
        if (existing is not null)
        {
            await authorization.EnsureAsync(
                executionContext, command.TenantId, WmsPermissions.ReceiptPerform, existing.OwnerId, existing.WarehouseId, cancellationToken);
            var current = await composer.ComposeAsync(existing, cancellationToken);
            receipts.Record(current);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return new OpenedInboundDocument(current, Created: false);
        }

        var owner = await owners.GetSelfAsync(command.TenantId, cancellationToken);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.ReceiptPerform, owner.Id.Value, command.WarehouseId, cancellationToken);
        var warehouse = await warehouses.GetAsync(command.TenantId, new WarehouseId(command.WarehouseId), cancellationToken)
            ?? throw WmsNotFound.Warehouse(command.WarehouseId);
        // Una bodega inactiva no recibe (decisión del owner, 2026-11-28, spec 6.1): 422 con su propio código, no 404.
        if (!warehouse.IsActive)
        {
            throw new WmsDomainException(WmsErrorCodes.WarehouseInactive, "La bodega está inactiva; actívala para recibir en ella.");
        }

        if (warehouse.ReceivingDockId is null)
        {
            throw new WmsDomainException(
                WmsErrorCodes.InboundWarehouseWithoutDock, "La bodega no tiene un muelle de recepción: configúralo antes de recibir.");
        }

        var order = await orders.GetAsync(command.TenantId, command.SourceId, cancellationToken);
        if (order is not { Status: WmsPurchaseOrderStatus.Confirmed }
            || await documents.HasClosedForSourceAsync(command.TenantId, command.SourceType, command.SourceId, cancellationToken))
        {
            throw new WmsDomainException(
                WmsErrorCodes.InboundSourceNotReceivable, "La orden de compra no se puede recibir: tiene que estar confirmada y sin recepción cerrada.");
        }

        var state = await stockStates.FindAsync(command.TenantId, InventoryDocumentTypes.PurchaseOrder, command.SourceId, cancellationToken);
        if (state is { Status: DocumentStockStatus.Received })
        {
            throw new WmsDomainException(
                WmsErrorCodes.InboundAlreadyReceived, "El inventario básico ya sumó esta orden: no se recibe otra vez con el WMS.");
        }

        // Para que las lecturas encuentren perfil (barras, seguimiento, unidad) y para frenar la variante que Catalog no conoce.
        foreach (var variantId in order.Lines.Where(line => line.VariantId is not null).Select(line => line.VariantId!.Value).Distinct())
        {
            await profiles.GetOrCreateDefaultAsync(command.TenantId, variantId, cancellationToken);
        }

        var now = clock.UtcNow;
        var document = InboundDocument.Open(
            command.TenantId,
            owner.Id.Value,
            warehouse.Id.Value,
            command.SourceType,
            order.Id,
            order.Number,
            order.SupplierName,
            [.. order.Lines.Select(line => new InboundLineSnapshot(line.LineId, line.VariantId, line.Code, line.Name, line.Quantity))],
            member,
            now);
        documents.Add(document);
        auditRecorder.Record(
            command.TenantId,
            executionContext.SubjectId,
            WmsActorType.Human,
            InboundOpened,
            Resources.InboundDocument,
            document.Id.ToString(),
            new Dictionary<string, string?>
            {
                ["sourceType"] = document.SourceType,
                ["sourceId"] = document.SourceId.ToString(),
                ["sourceNumber"] = document.SourceNumber,
                ["warehouseId"] = document.WarehouseId.ToString(),
            },
            now);

        // Enviado antes de componer: la ficha lee perfiles e identificadores recién creados.
        await unitOfWork.FlushAsync(cancellationToken);
        var dto = await composer.ComposeAsync(document, cancellationToken);
        receipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new OpenedInboundDocument(dto, Created: true);
    }
}
