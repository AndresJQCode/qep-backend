using BuildingBlocks.Application;
using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

/// <summary>
/// Los tres cambios de estado sin cuerpo: <c>Send</c>, <c>Receive</c> y <c>Cancel</c>. Confirmar trae líneas y va aparte
/// (<see cref="ConfirmPurchaseOrderCommand"/>).
/// </summary>
public sealed record TransitionPurchaseOrderCommand(
    Guid TenantId,
    Guid OrderId,
    long ExpectedVersion,
    PurchaseOrderAction Action)
    : ICommand<PurchaseOrderDetailDto>;

/// <summary>
/// Un handler para enviar, recibir y cancelar. Enviar una orden externa con el ajuste <c>AutoConfirmOnSend</c> encendido la deja confirmada en el mismo guardado. Enviar vuelve a mirar el proveedor: si lo desactivaron (o ya no está) después del
/// alta, 422 <c>supplier_inactive</c> y la orden sigue en borrador. Cancelar no tiene reglas extra. Recibir responde 422
/// <c>receive_by_wms</c> con el WMS recibiendo y, tarjeta 613, 422 <c>lines_unlinked</c> si una orden vinculada tiene líneas por
/// vincular (después del 409 de estado: sólo una orden <c>Confirmed</c> llega a mirar sus líneas).
/// <para>Mayorista fase 3: una orden vinculada (el modo fijado al guardar, D-10) se envía creando el pedido en el mayorista
/// (<see cref="IWholesaleOrderIntake"/>, idempotente, D-8) y adopta sus líneas; cancelarla en <c>Sent</c> anula primero el
/// pedido (D-12): si el mayorista ya lo aprobó, el 409 sale de ahí y la orden no cambia. Cancelar un borrador vinculado anula
/// el pedido que haya dejado un envío que no terminó de guardarse (revisión del bloque B, M1).</para>
/// </summary>
public sealed class TransitionPurchaseOrderHandler(
    IExecutionContext executionContext,
    IMembershipDirectory membershipDirectory,
    IClock clock,
    IPurchasesSupplierLookup suppliers,
    IPurchaseOrderRepository orders,
    IPurchasesUnitOfWork unitOfWork,
    IPurchasesAuditPublisher auditPublisher,
    IPurchaseOrderEventPublisher events,
    PurchaseOrderComposer composer,
    IWholesaleOrderIntake wholesaleOrders,
    PurchaseOrderEmailDelivery emailDelivery,
    IReceivingModeReader receivingMode,
    IPurchasesSettingsRepository settings,
    IPurchasesCatalogLookup catalog,
    SupplierCostRecorder costRecorder)
    : ICommandHandler<TransitionPurchaseOrderCommand, PurchaseOrderDetailDto>
{
    private static readonly string[] StatusField = ["status"];

    public async Task<PurchaseOrderDetailDto> HandleAsync(TransitionPurchaseOrderCommand command, CancellationToken cancellationToken)
    {
        var auditAction = command.Action switch
        {
            PurchaseOrderAction.Send => PurchasesAuditActions.Sent,
            PurchaseOrderAction.Receive => PurchasesAuditActions.Received,
            PurchaseOrderAction.Cancel => PurchasesAuditActions.Cancelled,
            _ => throw new ArgumentOutOfRangeException(
                nameof(command), command.Action, "Only send, receive and cancel go through this handler."),
        };

        PurchasesAuthorization.EnsureAuthorized(executionContext, command.TenantId, PurchasesPermissions.OrderManage);
        var memberId = await PurchasesAuthorization.ResolveMemberAsync(
            executionContext, membershipDirectory, command.TenantId, cancellationToken);
        var order = await orders.GetAsync(command.TenantId, new PurchaseOrderId(command.OrderId), cancellationToken)
            ?? throw PurchasesConflicts.NotFound(command.OrderId);
        PurchasesConflicts.EnsureVersion(order, command.ExpectedVersion);
        PurchasesConflicts.EnsureAllowed(order, command.Action);

        // Spec T3a §5.6.1: con el WMS recibiendo, la orden se recibe contando en la bodega (el cierre del documento la marca).
        if (command.Action == PurchaseOrderAction.Receive
            && await receivingMode.IsReceivingEnabledAsync(command.TenantId, cancellationToken))
        {
            throw new PurchasesDomainException(
                PurchasesErrorCodes.ReceiveByWms, "Este tenant recibe con el WMS: la orden se recibe contando en la bodega.");
        }

        // Tarjeta 613: una orden vinculada con líneas por vincular no se recibe a mano. Va después del 422 del WMS: con el WMS
        // recibiendo la orden no se recibe aquí de ninguna forma, y vincular no la habilitaría. Nada se guarda ni se publica.
        if (command.Action == PurchaseOrderAction.Receive && order.IsLinked)
        {
            var ownVariants = await PurchaseOrderComposer.OwnVariantsAsync(catalog, order, cancellationToken);
            if (order.UnlinkedLines(ownVariants.Keys.ToHashSet()).Count > 0)
            {
                throw PurchasesConflicts.LinesUnlinked();
            }
        }

        PurchasesSupplierRef? supplier = null;
        if (command.Action == PurchaseOrderAction.Send)
        {
            supplier = await suppliers.FindAsync(command.TenantId, order.SupplierId, cancellationToken);
            if (supplier is not { IsActive: true })
            {
                throw PurchaseOrderLineBuilder.SupplierInactive();
            }
        }

        // Una sola lectura del reloj: la orden, su evento y la auditoría llevan la misma hora.
        var now = clock.UtcNow;
        // Con el mayorista ya cumplido (pedido creado o anulado), el guardado que sigue no se cancela con el token del request: un
        // guardado cortado dejaría a la orden sin saber lo que pasó afuera (spec 2026-12-11 CA9).
        var wholesalerDone = false;

        // Spec 2026-12-03: con el ajuste encendido la orden externa sale confirmada tal cual se pidió, en este mismo guardado.
        // Tarjeta 615, CA-3: confirmarla también deja el costo en los vínculos del proveedor, así que va en una transacción (con el
        // candado de cada variante). Sólo se abre en ese camino: enviar sin el ajuste no cambia nada más que el estado.
        var confirmsOnSend = command.Action == PurchaseOrderAction.Send
            && !order.IsLinked
            && await settings.FindAsync(command.TenantId, cancellationToken) is { AutoConfirmOnSend: true };
        await using var transaction = confirmsOnSend ? await unitOfWork.BeginTransactionAsync(cancellationToken) : null;

        switch (command.Action)
        {
            case PurchaseOrderAction.Send when order.IsLinked:
                var submitted = await wholesaleOrders.SubmitAsync(
                    new WholesaleIntakeRequest(
                        command.TenantId,
                        order.SupplierTenantId!.Value,
                        order.Id.Value,
                        order.Number,
                        order.Notes,
                        order.Lines
                            .Select(line => new WholesaleIntakeLine(line.Id, line.SupplierVariantId!.Value, line.Quantity!.Value))
                            .ToList(),
                        order.Currency),
                    cancellationToken);
                wholesalerDone = true;
                order.SendToWholesaler(
                    submitted.OrderId, submitted.OrderNumber, submitted.Lines, memberId, clock.UtcNow, submitted.ShowPrices);
                break;
            case PurchaseOrderAction.Send:
                if (confirmsOnSend)
                {
                    // Una línea sin cantidad o sin costo deja la orden enviada y sin confirmar: entonces no hay costo que registrar.
                    if (order.SendAutoConfirmed(memberId, clock.UtcNow))
                    {
                        await costRecorder.RecordAsync(order, now, cancellationToken);
                    }
                }
                else
                {
                    order.Send(memberId, clock.UtcNow);
                }

                break;
            case PurchaseOrderAction.Receive:
                order.Receive(memberId, now);
                // Justo después de la mutación: la versión del evento es la que dejó Receive. Sale en el mismo SaveChanges.
                events.PublishReceived(order, PurchaseOrderEventOrigins.Manual, now);
                break;
            default:
                // D-12 en Sent; en Draft (revisión del bloque B, M1) el envío pudo dejar un pedido sin que la orden lo supiera.
                if (order is { IsLinked: true, Status: PurchaseOrderStatus.Sent or PurchaseOrderStatus.Draft })
                {
                    await wholesaleOrders.CancelAsync(
                        command.TenantId, order.SupplierTenantId!.Value, order.Id.Value, order.Number, order.LinkedOrderId,
                        cancellationToken);
                    wholesalerDone = true;
                }

                order.Cancel(memberId, clock.UtcNow);
                break;
        }

        // Sin correo del proveedor no hay intento: el «sin correo» se conoce antes de guardar y queda en el mismo guardado.
        var sendsEmail = supplier is { Email: { } address } && !string.IsNullOrWhiteSpace(address);
        if (command.Action == PurchaseOrderAction.Send && !sendsEmail)
        {
            order.RecordEmail(PurchaseOrderEmailStatus.NoRecipient, null, now);
        }

        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            auditAction,
            PurchasesAuditActions.Resources.PurchaseOrder,
            order.Id.ToString(),
            "success",
            StatusField,
            now);
        await unitOfWork.SaveChangesAsync(wholesalerDone ? CancellationToken.None : cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        var detail = await composer.DetailAsync(order, cancellationToken);
        if (!sendsEmail)
        {
            return detail;
        }

        // La orden ya está enviada y guardada: el correo va después y su fallo no la deshace.
        var email = await emailDelivery.DeliverAsync(order, detail, supplier!, executionContext.SubjectId, clock.UtcNow, cancellationToken);
        return detail with { Email = email };
    }
}
